using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Primitives;
using SriCare.Hosting;
using Yarp.ReverseProxy.Configuration;

namespace SriCare.ApiGateway;

internal sealed class ConsulProxy(ConsulDiscovery consul, IConfiguration settings, ILogger<ConsulProxy> log)
    : BackgroundService, IProxyConfigProvider
{
    private static readonly RouteConfig[] Routes =
    [
        .. new[] { "register/request-otp", "register/verify-otp", "register/complete", "login", "refresh", "logout", "forgot-password", "reset-password" }
            .Select(action => Route("auth-" + action, "identity", "/api/v1/auth/" + action, "anonymous", ["POST"], "auth")),
        Route("auth-change-password", "identity", "/api/v1/auth/change-password", "default", ["POST"], "auth"),
        Route("customer", "customer", "/api/v1/customers/{**rest}", "customer"),
        Route("catalog", "core", "/api/v1/catalog/{**rest}", "anonymous", ["GET"]),
        Route("subscriptions", "core", "/api/v1/subscriptions/{**rest}", "customer"),
        Route("subscription-operations", "core", "/api/v1/subscription-operations/{**rest}", "customer"),
        Route("bills", "core", "/api/v1/bills/{**rest}", "customer"),
        Route("payments", "payment", "/api/v1/payments", "customer", ["GET", "POST"]),
        Route("payment-detail", "payment", "/api/v1/payments/{id:guid}", "customer", ["GET"]),
        Route("payment-status", "payment", "/api/v1/payments/{id:guid}/status", "customer", ["GET"]),
        Route("payment-reconcile", "payment", "/api/v1/payments/{id:guid}/reconcile", "customer", ["POST"]),
        Route("notifications", "notification", "/api/v1/notifications/{**rest}", "customer"),
        Route("admin-catalog", "core", "/api/v1/admin/catalog/{**rest}", "administrator"),
        Route("admin-bills", "core", "/api/v1/admin/bills/{**rest}", "administrator"),
        Route("admin-customers", "customer", "/api/v1/admin/customers/{**rest}", "administrator"),
        Route("admin-subscribers", "customer", "/api/v1/admin/subscribers/{**rest}", "administrator"),
        Route("dashboard", "wso2", "/api/v1/dashboard", "customer", ["GET"]),
        Route("checkout", "gateway", "/checkout/{id:guid}", "anonymous", ["GET", "POST"], "auth")
    ];
    private static readonly string[] Services = Routes.Select(x => x.ClusterId!).Distinct().ToArray();
    private ProxySnapshot current = new(Routes, Services.Select(name => new ClusterConfig { ClusterId = name }).ToArray());
    private string? fingerprint;
    public IProxyConfig GetConfig() => Volatile.Read(ref current);
    public bool Ready => GetConfig().Clusters.All(cluster => cluster.Destinations?.Count > 0);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var period = new PeriodicTimer(TimeSpan.FromSeconds(3));
        do
        {
            var clusters = await Task.WhenAll(Services.Select(name => ResolveAsync(name, ct)));
            var change = string.Join('|', clusters.Select(cluster => cluster.ClusterId + ":" +
                string.Join(',', cluster.Destinations!.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value.Address}"))));
            if (change != fingerprint)
            {
                fingerprint = change;
                var previous = Interlocked.Exchange(ref current, new ProxySnapshot(Routes, clusters));
                previous.SignalChange();
            }
        } while (await period.WaitForNextTickAsync(ct));
    }

    private async Task<ClusterConfig> ResolveAsync(string name, CancellationToken ct)
    {
        IReadOnlyDictionary<string, Uri> destinations = new Dictionary<string, Uri>();
        try
        {
            if (consul.Enabled) destinations = await consul.FindAsync(name, ct);
            else if (Uri.TryCreate(settings[$"Gateway:Destinations:{name}"], UriKind.Absolute, out var manual))
                destinations = new Dictionary<string, Uri> { ["configured"] = manual };
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Service resolution for {Service} failed ({FailureType})", name, ex.GetType().Name);
        }
        return new ClusterConfig
        {
            ClusterId = name,
            LoadBalancingPolicy = "RoundRobin",
            Destinations = destinations.ToDictionary(x => x.Key, x => new DestinationConfig { Address = x.Value.AbsoluteUri })
        };
    }

    private static RouteConfig Route(string id, string cluster, string path, string authorization,
        string[]? methods = null, string? rateLimit = null) =>
        new() { RouteId = id, ClusterId = cluster, Match = new RouteMatch { Path = path, Methods = methods },
            AuthorizationPolicy = authorization, RateLimiterPolicy = rateLimit };

    private sealed class ProxySnapshot(RouteConfig[] routes, ClusterConfig[] clusters) : IProxyConfig
    {
        private readonly CancellationTokenSource changes = new();
        public IReadOnlyList<RouteConfig> Routes { get; } = routes;
        public IReadOnlyList<ClusterConfig> Clusters { get; } = clusters;
        public IChangeToken ChangeToken => new CancellationChangeToken(changes.Token);
        public void SignalChange() => changes.Cancel();
    }
}

internal sealed class ProxyReadiness(ConsulProxy proxy) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct) =>
        Task.FromResult(proxy.Ready ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("One or more destinations are unavailable."));
}
