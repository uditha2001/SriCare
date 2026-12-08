using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using SriCare.Contracts;

namespace SriCare.Hosting;

public sealed class RemoteOptions
{
    public string? BaseUrl { get; set; }
    public string? ServiceName { get; set; }
    public string? Key { get; set; }
    public int TimeoutSeconds { get; set; } = 5;
    public int ReadRetries { get; set; } = 1;
}

public sealed class CorrelationHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.TryAddWithoutValidation(ServiceHosting.CorrelationHeader,
            accessor.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("D"));
        return base.SendAsync(request, ct);
    }
}

internal sealed class ReadRetryHandler(int retries) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method != HttpMethod.Get)
            return await base.SendAsync(request, ct);

        for (var attempt = 0; attempt < retries; attempt++)
        {
            try
            {
                using var read = new HttpRequestMessage(HttpMethod.Get, request.RequestUri)
                {
                    Version = request.Version,
                    VersionPolicy = request.VersionPolicy
                };
                foreach (var header in request.Headers)
                    read.Headers.TryAddWithoutValidation(header.Key, header.Value);
                var response = await base.SendAsync(read, ct);
                if (response.StatusCode is not (HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
                    return response;
                response.Dispose();
            }
            catch (HttpRequestException) when (!ct.IsCancellationRequested)
            {
                // A read has no side effects and can use the remaining request timeout.
            }
            await Task.Delay(TimeSpan.FromMilliseconds(100 * (attempt + 1)), ct);
        }
        return await base.SendAsync(request, ct);
    }
}

public static class RemoteClients
{
    public static void AddRemote<T, TImpl>(this WebApplicationBuilder builder, string name)
        where T : class where TImpl : class, T
    {
        builder.Services.Configure<RemoteOptions>(name, builder.Configuration.GetSection($"Integrations:{name}"));
        builder.Services.AddTransient<CorrelationHandler>();
        builder.Services.AddHttpClient<T, TImpl>((services, client) =>
        {
            var settings = services.GetRequiredService<IOptionsMonitor<RemoteOptions>>().Get(name);
            if (Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var uri))
                client.BaseAddress = uri;
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 1, 60));
            if (!string.IsNullOrWhiteSpace(settings.Key))
                client.DefaultRequestHeaders.Add("X-Internal-Key", settings.Key);
        }).AddHttpMessageHandler<CorrelationHandler>()
            .AddHttpMessageHandler(services => new ReadRetryHandler(Math.Clamp(
                services.GetRequiredService<IOptionsMonitor<RemoteOptions>>().Get(name).ReadRetries, 0, 2)))
            .AddHttpMessageHandler(services => new ConsulRouteHandler(services.GetRequiredService<ConsulDiscovery>(),
                services.GetRequiredService<IOptionsMonitor<RemoteOptions>>().Get(name)));
        builder.Services.AddHealthChecks().AddCheck(name, new RemoteReadiness(
            builder.Configuration.GetSection($"Integrations:{name}").Get<RemoteOptions>() ?? new()), tags: ["ready"]);
    }

    public static async Task<T?> SendAsync<T>(this HttpClient client, HttpMethod method, string path,
        object? body, CancellationToken ct) where T : class
    {
        if (client.BaseAddress is null)
            throw new HttpRequestException("Dependency base URL is missing.");
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct)
            ?? throw new HttpRequestException("Dependency returned an empty response.");
    }
}

internal sealed class RemoteReadiness(RemoteOptions options) : IHealthCheck
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(3) };

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct)
    {
        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var endpoint))
            return HealthCheckResult.Unhealthy("Dependency URL is not configured.");
        using var response = await Client.GetAsync(new Uri(endpoint, "/health/ready"), ct);
        return response.IsSuccessStatusCode ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Dependency is not ready.");
    }
}

public interface ICustomerServiceClient
{
    Task<SubscriberDetails?> VerifyAsync(string mobile, CancellationToken ct);
    Task<SubscriberDetails?> VerifyOwnershipAsync(Guid customerId, Guid subscriberId, CancellationToken ct);
    Task<CustomerContact?> ContactAsync(Guid customerId, CancellationToken ct);
    Task<Page<BillingAccount>?> BillingAccountsAsync(int offset, CancellationToken ct);
}

public sealed class CustomerServiceClient(HttpClient http) : ICustomerServiceClient
{
    public Task<SubscriberDetails?> VerifyAsync(string mobile, CancellationToken ct) =>
        http.SendAsync<SubscriberDetails>(HttpMethod.Post, "/internal/v1/subscribers/verify", new VerifySubscriber(mobile), ct);
    public Task<SubscriberDetails?> VerifyOwnershipAsync(Guid customerId, Guid subscriberId, CancellationToken ct) =>
        http.SendAsync<SubscriberDetails>(HttpMethod.Post, "/internal/v1/subscribers/verify-ownership",
            new VerifyOwnership(customerId, subscriberId), ct);
    public Task<CustomerContact?> ContactAsync(Guid customerId, CancellationToken ct) =>
        http.SendAsync<CustomerContact>(HttpMethod.Get, $"/internal/v1/customers/{customerId}", null, ct);
    public Task<Page<BillingAccount>?> BillingAccountsAsync(int offset, CancellationToken ct) =>
        http.SendAsync<Page<BillingAccount>>(HttpMethod.Get, $"/internal/v1/subscribers/billing-accounts?offset={offset}&limit=100", null, ct);
}

public interface IMessagePublisher
{
    Task PublishAsync(MessageEnvelope message, CancellationToken ct);
}

public sealed class OutboxMessage
{
    public Guid Id { get; set; }
    public string MessageType { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public DateTimeOffset? DiscardedAt { get; set; }
    public int RetryCount { get; set; }

    public static OutboxMessage From(MessageEnvelope message, DateTimeOffset? expiration = null) => new()
    {
        Id = message.MessageId,
        MessageType = message.MessageType,
        Payload = JsonSerializer.Serialize(message),
        CreatedAt = message.OccurredAt,
        ExpiresAt = expiration
    };

    public static void Configure(EntityTypeBuilder<OutboxMessage> entity, string schema = "public")
    {
        entity.ToTable("outbox_messages", schema);
        entity.Property(x => x.Payload).HasColumnType("jsonb");
        entity.Property(x => x.MessageType).HasMaxLength(100);
        entity.HasIndex(x => new { x.ProcessedAt, x.CreatedAt });
        entity.HasIndex(x => x.ExpiresAt);
    }
}

public static class DevelopmentOutbox
{
    public static void MapDevelopmentOutbox<T>(this WebApplication app) where T : DbContext
    {
        if (Broker.Enabled(app.Configuration) || !app.Environment.IsDevelopment() || !app.Configuration.GetValue<bool>("Demo:IntegrationEndpoints"))
            return;
        app.MapGet("/internal/v1/development/outbox", async (int? offset, int? limit, HttpContext http, CancellationToken ct) =>
        {
            var db = http.RequestServices.GetRequiredService<T>();
            var page = ServiceHosting.Pagination(offset, limit);
            var now = DateTimeOffset.UtcNow;
            var rows = await db.Set<OutboxMessage>().AsNoTracking()
                .Where(x => x.ProcessedAt == null && x.DiscardedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now))
                .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Skip(page.Offset).Take(page.Limit).Select(x => x.Payload).ToListAsync(ct);
            return rows.Select(x => JsonSerializer.Deserialize<MessageEnvelope>(x)!);
        }).RequireAuthorization(ServiceHosting.Internal);
    }
}

public sealed class NoticeProtection(IConfiguration configuration)
{
    public string Protect(string content)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plain = Encoding.UTF8.GetBytes(content);
        var packed = new byte[28 + plain.Length];
        nonce.CopyTo(packed, 0);
        using var aes = new AesGcm(Key(), 16);
        aes.Encrypt(nonce, plain, packed.AsSpan(28), packed.AsSpan(12, 16));
        return Convert.ToBase64String(packed);
    }

    public string Unprotect(string content)
    {
        var packed = Convert.FromBase64String(content);
        if (packed.Length < 28) throw new CryptographicException("Invalid notification payload.");
        var plain = new byte[packed.Length - 28];
        using var aes = new AesGcm(Key(), 16);
        aes.Decrypt(packed.AsSpan(0, 12), packed.AsSpan(28), packed.AsSpan(12, 16), plain);
        return Encoding.UTF8.GetString(plain);
    }

    private byte[] Key()
    {
        var key = configuration["Security:NoticeKey"];
        if (string.IsNullOrEmpty(key) || Convert.FromBase64String(key).Length != 32)
            throw new InvalidOperationException("Configure Security:NoticeKey as a base64 256-bit key.");
        return Convert.FromBase64String(key);
    }
}
