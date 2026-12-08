using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace SriCare.Hosting;

public sealed class ApiException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
    public static ApiException Invalid(string message) => new(400, message);
    public static ApiException Missing() => new(404, "Resource was not found.");
    public static ApiException Conflict(string message) => new(409, message);
}

public sealed record Page<T>(IReadOnlyList<T> Items, int Offset, int Limit);

public static class ServiceHosting
{
    public const string Internal = "Internal";
    public const string CorrelationHeader = "X-Correlation-Id";

    public static WebApplicationBuilder AddService(this WebApplicationBuilder builder, bool jwt = true)
    {
        builder.AddConsul();
        builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
            context.ProblemDetails.Extensions["correlationId"] = context.HttpContext.TraceIdentifier);
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        builder.Services.AddOpenApi();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddHealthChecks();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddAuthorizationBuilder().AddPolicy(Internal,
            policy => policy.AddAuthenticationSchemes(Internal).RequireAuthenticatedUser());
        var authentication = builder.Services.AddAuthentication(jwt ? JwtBearerDefaults.AuthenticationScheme : Internal);
        authentication.AddScheme<AuthenticationSchemeOptions, InternalAuthentication>(Internal, _ => { });
        if (jwt)
        {
            var settings = JwtSettings.Read(builder.Configuration);
            builder.Services.AddSingleton(settings);
            authentication.AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new()
                {
                    ValidateIssuerSigningKey = true,
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidIssuer = settings.Issuer,
                    ValidAudience = settings.Audience,
                    IssuerSigningKey = settings.SigningKey,
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    NameClaimType = "sub",
                    RoleClaimType = "role",
                    ClockSkew = TimeSpan.FromSeconds(15)
                };
            });
        }

        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            options.AddPolicy("auth", http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Clamp(builder.Configuration.GetValue("Security:AuthRequestsPerMinute", 20), 1, 120),
                    Window = TimeSpan.FromMinutes(1)
                }));
        });
        return builder;
    }

    public static void AddDatabase<T>(this WebApplicationBuilder builder) where T : DbContext
    {
        var connection = builder.Configuration.GetConnectionString("Database");
        builder.Services.AddDbContext<T>(options => options.UseNpgsql(connection));
        builder.Services.AddHealthChecks().AddCheck<DatabaseReadiness<T>>("postgres", tags: ["ready"]);
    }

    public static WebApplication BuildService(this WebApplicationBuilder builder, Action<WebApplication>? beforeAuthorization = null)
    {
        var app = builder.Build();
        app.Use(async (http, next) =>
        {
            if (Guid.TryParse(http.Request.Headers[CorrelationHeader], out var correlation))
                http.TraceIdentifier = correlation.ToString("D");
            else
                http.TraceIdentifier = Guid.NewGuid().ToString("D");
            http.Response.Headers[CorrelationHeader] = http.TraceIdentifier;
            using var scope = app.Logger.BeginScope(new Dictionary<string, object>
            {
                ["Service"] = app.Environment.ApplicationName,
                ["CorrelationId"] = http.TraceIdentifier
            });
            await next();
        });
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            SuppressDiagnosticsCallback = context => context.Exception is ApiException or BadHttpRequestException,
            ExceptionHandler = async http =>
        {
            var exception = http.Features.Get<IExceptionHandlerFeature>()!.Error;
            var (status, detail) = exception switch
            {
                ApiException api => (api.Status, api.Message),
                BadHttpRequestException bad => (bad.StatusCode, "The request is invalid."),
                DbUpdateConcurrencyException => (409, "The record changed. Retry the operation."),
                DbUpdateException { InnerException: PostgresException { SqlState: "23505" } } =>
                    (409, "A record already exists for this request."),
                PostgresException { SqlState: "40001" or "40P01" } => (409, "The operation conflicted. Retry it."),
                HttpRequestException or TaskCanceledException => (503, "A dependency is unavailable."),
                System.Text.Json.JsonException => (400, "The message payload is invalid."),
                _ => (500, "An unexpected error occurred.")
            };
            await Results.Problem(statusCode: status, detail: detail).ExecuteAsync(http);
            }
        });
        app.UseStatusCodePages();
        if (!app.Environment.IsDevelopment() && app.Configuration.GetValue("Security:RedirectHttps", true))
        {
            app.UseHsts();
            app.UseHttpsRedirection();
        }
        beforeAuthorization?.Invoke(app);
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapOpenApi();
        if (app.Environment.IsDevelopment())
            app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "Sri-Care API v1"));
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") }).AllowAnonymous();
        return app;
    }

    public static Guid CustomerId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue("customer_id"), out var id) && id != Guid.Empty
            ? id : throw new ApiException(403, "A customer account is required.");

    public static (int Offset, int Limit) Pagination(int? offset, int? limit)
    {
        if (offset < 0 || limit is < 1 or > 100)
            throw ApiException.Invalid("Offset must be non-negative and limit must be 1 to 100.");
        return (offset ?? 0, limit ?? 25);
    }

    public static bool SecretEquals(string? expected, string? actual)
    {
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrEmpty(actual))
            return false;
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(actual)));
    }

    public static async Task InitializeAsync<T>(this WebApplication app,
        Func<IServiceProvider, CancellationToken, Task>? seed = null) where T : DbContext
    {
        if (AppDomain.CurrentDomain.GetAssemblies().Any(assembly => assembly.GetName().Name == "Microsoft.EntityFrameworkCore.Design"))
            return;
        await using var scope = app.Services.CreateAsyncScope();
        if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
            await scope.ServiceProvider.GetRequiredService<T>().Database.MigrateAsync();
        if (seed is not null && app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("Demo:Enabled"))
            await seed(scope.ServiceProvider, CancellationToken.None);
    }
}

internal sealed class InternalAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder, IConfiguration config)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!ServiceHosting.SecretEquals(config["Security:InternalKey"], Request.Headers["X-Internal-Key"].ToString()))
            return Task.FromResult(AuthenticateResult.NoResult());
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "service-client")], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}

public sealed record JwtSettings(string Issuer, string Audience, SymmetricSecurityKey SigningKey)
{
    public static JwtSettings Read(IConfiguration configuration)
    {
        var key = configuration["Security:JwtKey"];
        if (key is null || Encoding.UTF8.GetByteCount(key) < 32)
            throw new InvalidOperationException("Configure Security:JwtKey with at least 32 bytes.");
        return new(configuration["Security:Issuer"] ?? "SriCare", configuration["Security:Audience"] ?? "SriCare.Api",
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)));
    }
}

internal sealed class DatabaseReadiness<T>(IServiceScopeFactory scopes) : IHealthCheck where T : DbContext
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<T>();
        return await db.Database.CanConnectAsync(ct) && !(await db.Database.GetPendingMigrationsAsync(ct)).Any()
            ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Database unavailable or migrations pending.");
    }
}

