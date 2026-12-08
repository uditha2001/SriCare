using System.Diagnostics;
using System.Threading.RateLimiting;
using SriCare.ApiGateway;
using SriCare.Hosting;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Transforms;

var builder = WebApplication.CreateBuilder(args).AddService();
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("customer", policy => policy.RequireRole("Customer"))
    .AddPolicy("administrator", policy => policy.RequireRole("Administrator"));
builder.Services.AddRateLimiter(options => options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
    RateLimitPartition.GetFixedWindowLimiter(http.User.Identity?.Name ?? http.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { Window = TimeSpan.FromMinutes(1), PermitLimit = 240 })));
var origins = builder.Configuration.GetSection("Gateway:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.WithOrigins(origins).WithHeaders("Authorization", "Content-Type", "Idempotency-Key", "X-SriCare-Browser", ServiceHosting.CorrelationHeader)
        .WithMethods("GET", "POST", "PUT", "PATCH", "OPTIONS").AllowCredentials()));
builder.Services.AddSingleton<ConsulProxy>();
builder.Services.AddSingleton<IProxyConfigProvider>(services => services.GetRequiredService<ConsulProxy>());
builder.Services.AddHostedService(services => services.GetRequiredService<ConsulProxy>());
builder.Services.AddHealthChecks().AddCheck<ProxyReadiness>("proxy-destinations", tags: ["ready"]);
builder.Services.AddReverseProxy().AddTransforms(transforms =>
{
    transforms.AddRequestTransform(context =>
    {
        context.ProxyRequest.Headers.Remove(ServiceHosting.CorrelationHeader);
        context.ProxyRequest.Headers.TryAddWithoutValidation(ServiceHosting.CorrelationHeader, context.HttpContext.TraceIdentifier);
        context.ProxyRequest.Headers.Remove("X-Internal-Key");
        if (context.HttpContext.Request.Path == "/api/v1/dashboard") context.Path = "/api/v1/dashboard/";
        return ValueTask.CompletedTask;
    });
});

var app = builder.BuildService(beforeAuthorization: pipeline => pipeline.UseCors());
app.Use(async (http, next) =>
{
    var start = Stopwatch.GetTimestamp();
    await next(http);
    app.Logger.LogInformation("Gateway {Method} {Endpoint} returned {Status} in {DurationMs} ms",
        http.Request.Method, http.GetEndpoint()?.DisplayName, http.Response.StatusCode,
        Stopwatch.GetElapsedTime(start).TotalMilliseconds);
});
app.MapReverseProxy();
await app.RunAsync();
