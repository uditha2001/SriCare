using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text;
using System.Text.Json;
using SriCare.Contracts;
using SriCare.Hosting;

var builder = WebApplication.CreateBuilder(args).AddService(jwt: false);
builder.Services.AddSingleton<WebhookSignatures>();
builder.Services.AddTransient<CorrelationHandler>();
builder.Services.AddHttpClient("webhooks", client => client.Timeout = TimeSpan.FromSeconds(8))
    .AddHttpMessageHandler<CorrelationHandler>();
var app = builder.BuildService();
var sessions = new ConcurrentDictionary<Guid, GatewayState>();
var gateway = app.MapGroup("/api/v1/gateway/payments").RequireAuthorization(ServiceHosting.Internal);
gateway.MapPost("", (GatewayRequest request) =>
{
    if (request.PaymentId == Guid.Empty || request.Amount <= 0 || request.Currency != "LKR" ||
        decimal.Round(request.Amount, 2) != request.Amount)
        throw ApiException.Invalid("The payment session request is invalid.");
    var publicUrl = builder.Configuration["Gateway:PublicUrl"];
    if (!Uri.TryCreate(publicUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        throw new InvalidOperationException("Configure Gateway:PublicUrl.");
    var state = sessions.GetOrAdd(request.PaymentId, id =>
    {
        var capability = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        return new GatewayState(new GatewaySession(id, Guid.NewGuid(), "Processing", request.Amount, request.Currency,
            new Uri(uri, $"/checkout/{id:D}?key={capability}").AbsoluteUri), capability);
    });
    lock (state)
    {
        if (state.Session.Amount != request.Amount || state.Session.Currency != request.Currency)
            throw ApiException.Conflict("This payment identifier has already been used.");
        return state.Session;
    }
});
gateway.MapGet("/{id:guid}", (Guid id) => Find(id).Session);
if (app.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Demo:IntegrationEndpoints"))
{
    gateway.MapPost("/{id:guid}/simulate", async (Guid id, Simulation request, WebhookSignatures signatures,
        IHttpClientFactory clients, CancellationToken ct) => await SimulateAsync(id, request, signatures, clients, ct));
    app.MapGet("/checkout/{id:guid}", (Guid id, HttpContext http) =>
    {
        var state = Checkout(id, http);
        var key = HtmlEncoder.Default.Encode(state.Capability);
        return Results.Content($$"""
            <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>Sri-Care simulated checkout</title>
            <style>body{font:1rem system-ui;background:#edf5fa;color:#102642;padding:2rem}
            main{max-width:32rem;margin:5vh auto;background:white;padding:2rem;border-radius:1rem}
            button,a{font:inherit;padding:.65rem;margin:.2rem;color:#094060} h1{line-height:1.2}</style>
            <main><p>Sri Tel Ltd · Sri-Care</p><h1>Simulated checkout</h1>
            <p>Amount <strong>LKR {{state.Session.Amount:F2}}</strong></p><p>Status {{state.Session.Status}}</p>
            <p>Choose a test outcome. This page uses no card details.</p>
            <form method="post" action="/checkout/{{id:D}}?key={{key}}">
            <button name="outcome" value="Succeeded">Simulate success</button>
            <button name="outcome" value="Failed">Simulate failure</button>
            <button name="outcome" value="Cancelled">Cancel payment</button></form>
            <p><a href="{{HtmlEncoder.Default.Encode(ReturnUrl(id))}}">View payment status</a></p></main></html>
            """, "text/html", Encoding.UTF8);
    });
    app.MapPost("/checkout/{id:guid}", async (Guid id, HttpContext http, WebhookSignatures signatures,
        IHttpClientFactory clients, CancellationToken ct) =>
    {
        Checkout(id, http);
        if (!http.Request.HasFormContentType) throw ApiException.Invalid("Submit the checkout form.");
        var form = await http.Request.ReadFormAsync(ct);
        await SimulateAsync(id, new Simulation(form["outcome"].ToString()), signatures, clients, ct);
        return Results.Redirect(ReturnUrl(id));
    });
}
app.Run();

async Task<object> SimulateAsync(Guid id, Simulation request, WebhookSignatures signatures,
    IHttpClientFactory clients, CancellationToken ct)
    {
        if (request.Outcome is not ("Succeeded" or "Failed" or "Cancelled"))
            throw ApiException.Invalid("Outcome must be Succeeded, Failed or Cancelled.");
        var state = Find(id);
        GatewayWebhook webhook;
        lock (state)
        {
            if (state.Webhook is not null && state.Webhook.Status != request.Outcome)
                throw ApiException.Conflict("This session already ended with a different outcome.");
            state.Session = state.Session with { Status = request.Outcome };
            webhook = state.Webhook ??= new GatewayWebhook(Guid.NewGuid(), id, state.Session.TransactionId,
                state.Session.Status, state.Session.Amount, state.Session.Currency);
        }
        if (!request.DeliverWebhook) return new { state.Session.Status, webhook.EventId, deliveries = 0 };
        var target = builder.Configuration["Gateway:WebhookUrl"];
        if (!Uri.TryCreate(target, UriKind.Absolute, out var callback) || callback.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("Configure Gateway:WebhookUrl.");
        var raw = JsonSerializer.SerializeToUtf8Bytes(webhook, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var client = clients.CreateClient("webhooks");
        var attempts = request.Duplicate ? 2 : 1;
        for (var i = 0; i < attempts; i++)
        {
            using var outgoing = new HttpRequestMessage(HttpMethod.Post, callback) { Content = new ByteArrayContent(raw) };
            outgoing.Content.Headers.ContentType = new("application/json");
            var signature = signatures.Sign(raw);
            if (!string.IsNullOrEmpty(signature))
                outgoing.Headers.Add("X-Webhook-Signature", signature);
            using var delivered = await client.SendAsync(outgoing, ct);
            if (!delivered.IsSuccessStatusCode) throw new ApiException(502, "Webhook delivery failed. Retry the same outcome.");
        }
        return new { state.Session.Status, webhook.EventId, deliveries = attempts };
}

GatewayState Checkout(Guid id, HttpContext http)
{
    var state = Find(id);
    if (!ServiceHosting.SecretEquals(state.Capability, http.Request.Query["key"].ToString()))
        throw ApiException.Missing();
    http.Response.Headers.CacheControl = "no-store";
    http.Response.Headers["Referrer-Policy"] = "no-referrer";
    http.Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'";
    return state;
}

string ReturnUrl(Guid id) => Uri.TryCreate(builder.Configuration["Gateway:ReturnUrl"], UriKind.Absolute, out var appUri)
    && appUri.Scheme is "http" or "https" ? new Uri(appUri, $"/payments/{id:D}").AbsoluteUri : $"/payments/{id:D}";

GatewayState Find(Guid id) => sessions.TryGetValue(id, out var state) ? state : throw ApiException.Missing();

sealed record Simulation(string Outcome, bool Duplicate = false, bool DeliverWebhook = true);
sealed class GatewayState(GatewaySession session, string capability)
{
    public GatewaySession Session { get; set; } = session;
    public string Capability { get; } = capability;
    public GatewayWebhook? Webhook { get; set; }
}

