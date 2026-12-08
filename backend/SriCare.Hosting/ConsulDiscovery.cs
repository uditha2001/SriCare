using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SriCare.Hosting;

public static class DiscoveryExtensions
{
    public static void AddConsul(this WebApplicationBuilder builder)
    {
        builder.Services.AddHttpClient<ConsulDiscovery>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(3);
            if (Uri.TryCreate(builder.Configuration["Consul:Url"], UriKind.Absolute, out var endpoint))
                client.BaseAddress = endpoint;
            if (builder.Configuration["Consul:Token"] is { Length: > 0 } token)
                client.DefaultRequestHeaders.Add("X-Consul-Token", token);
        });
        if (builder.Configuration["Consul:ServiceName"] is { Length: > 0 })
            builder.Services.AddHostedService<ConsulRegistration>();
    }
}

public sealed class ConsulDiscovery(HttpClient http)
{
    public bool Enabled => http.BaseAddress is not null;

    public async Task<IReadOnlyDictionary<string, Uri>> FindAsync(string name, CancellationToken ct)
    {
        if (!Enabled) return new Dictionary<string, Uri>();
        var entries = await http.GetFromJsonAsync<Entry[]>($"/v1/health/service/{Uri.EscapeDataString(name)}?passing=true", ct) ?? [];
        return entries.Select(x => x.Service)
            .Where(x => !string.IsNullOrEmpty(x.Address) && x.Port is > 0 and <= 65535)
            .ToDictionary(x => x.ID, x => new UriBuilder(
                x.Meta?.GetValueOrDefault("scheme") == "https" ? "https" : "http", x.Address, x.Port).Uri);
    }

    internal async Task RegisterAsync(string id, object registration, CancellationToken ct)
    {
        using var existing = await http.GetAsync($"/v1/agent/service/{Uri.EscapeDataString(id)}", ct);
        if (existing.IsSuccessStatusCode) return;
        using var result = await http.PutAsJsonAsync("/v1/agent/service/register?replace-existing-checks=true", registration, ct);
        result.EnsureSuccessStatusCode();
    }

    internal async Task DeregisterAsync(string id, CancellationToken ct)
    {
        using var result = await http.PutAsync($"/v1/agent/service/deregister/{Uri.EscapeDataString(id)}", null, ct);
        result.EnsureSuccessStatusCode();
    }

    private sealed record Entry(Instance Service);
    private sealed record Instance(string ID, string Address, int Port, Dictionary<string, string>? Meta);
}

internal sealed class ConsulRegistration(ConsulDiscovery consul, IConfiguration settings, ILogger<ConsulRegistration> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!consul.Enabled) return;
        var name = settings["Consul:ServiceName"]!;
        var address = settings["Consul:ServiceAddress"] ?? Environment.MachineName;
        var port = settings.GetValue("Consul:ServicePort", 8080);
        var scheme = settings["Consul:ServiceScheme"] ?? "http";
        var identifier = settings["Consul:ServiceId"] ?? $"{name}-{Environment.MachineName}";
        var registration = new
        {
            ID = identifier, Name = name, Address = address, Port = port,
            Tags = new[] { "sricare", "v1" }, Meta = new { scheme },
            Check = new
            {
                HTTP = new UriBuilder(scheme, address, port, "/health/ready").Uri.AbsoluteUri,
                Interval = "5s", Timeout = "2s", DeregisterCriticalServiceAfter = "1m"
            }
        };
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await consul.RegisterAsync(identifier, registration, ct);
                    await Task.Delay(TimeSpan.FromSeconds(30), ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    log.LogWarning("Consul registration for {Service} will retry ({FailureType})", name, ex.GetType().Name);
                    await Task.Delay(TimeSpan.FromSeconds(3), ct);
                }
            }
        }
        finally
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await consul.DeregisterAsync(identifier, timeout.Token); }
            catch (Exception ex) { log.LogWarning("Consul deregistration for {Service} failed ({FailureType})", name, ex.GetType().Name); }
        }
    }
}

internal sealed class ConsulRouteHandler(ConsulDiscovery consul, RemoteOptions options) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (consul.Enabled && !string.IsNullOrEmpty(options.ServiceName))
        {
            var healthy = await consul.FindAsync(options.ServiceName, ct);
            if (healthy.Count == 0) throw new HttpRequestException($"No healthy instances for {options.ServiceName}.");
            request.RequestUri = new Uri(healthy.Values.ElementAt(Random.Shared.Next(healthy.Count)),
                request.RequestUri!.PathAndQuery);
        }
        return await base.SendAsync(request, ct);
    }
}
