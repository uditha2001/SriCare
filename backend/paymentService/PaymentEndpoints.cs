using System.Security.Claims;
using SriCare.Hosting;

namespace SriCare.PaymentService;

public static class PaymentEndpoints
{
    public static void MapPayments(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1/payments").RequireAuthorization(p => p.RequireRole("Customer"));
        api.MapPost("", async (InitiatePayment request, ClaimsPrincipal user, HttpContext http, PaymentProcessor service, CancellationToken ct) =>
        {
            var payment = await service.InitiateAsync(user.CustomerId(), request, http.Request.Headers["Idempotency-Key"].ToString(), http.TraceIdentifier, ct);
            return Results.Accepted($"/api/v1/payments/{payment.Id}", payment);
        });
        api.MapGet("", (ClaimsPrincipal user, int? offset, int? limit, PaymentProcessor service, CancellationToken ct) =>
            service.ListAsync(user.CustomerId(), offset, limit, ct));
        api.MapGet("/{id:guid}", (Guid id, ClaimsPrincipal user, PaymentProcessor service, CancellationToken ct) =>
            service.GetAsync(user.CustomerId(), id, ct));
        api.MapGet("/{id:guid}/status", (Guid id, ClaimsPrincipal user, PaymentProcessor service, CancellationToken ct) =>
            service.GetAsync(user.CustomerId(), id, ct));
        api.MapPost("/{id:guid}/reconcile", (Guid id, ClaimsPrincipal user, HttpContext http, PaymentProcessor service, CancellationToken ct) =>
            service.ReconcileAsync(user.CustomerId(), id, http.TraceIdentifier, ct));
        app.MapPost("/api/v1/payments/webhooks/mock-gateway", async (HttpContext http, PaymentProcessor service, CancellationToken ct) =>
        {
            const int max = 16 * 1024;
            var buffer = new byte[max + 1];
            var length = await http.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, ct);
            if (length > max) return Results.Problem(statusCode: 413, detail: "Webhook body exceeds the limit.");
            var processed = await service.ProcessWebhookAsync(buffer[..length], http.Request.Headers["X-Webhook-Signature"].ToString(), http.TraceIdentifier, ct);
            return Results.Ok(new { processed });
        }).AllowAnonymous();
    }
}

