using System.Security.Claims;
using SriCare.Contracts;
using SriCare.Hosting;

namespace SriCare.CoreService.Modules.Billing;

public static class BillingEndpoints
{
    public static void MapBilling(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1/bills").RequireAuthorization(p => p.RequireRole("Customer"));
        foreach (var range in new[] { "", "current", "history" })
            api.MapGet(range == "" ? "" : "/" + range, (ClaimsPrincipal user, int? offset, int? limit, bool? payable, BillingService billing, CancellationToken ct) =>
                billing.ListAsync(user.CustomerId(), range, offset, limit, ct, payable == true));
        api.MapGet("/{id:guid}", (Guid id, ClaimsPrincipal user, BillingService billing, CancellationToken ct) => billing.GetAsync(user.CustomerId(), id, ct));
        api.MapGet("/outstanding", async (ClaimsPrincipal user, BillingService billing, CancellationToken ct) =>
            new { amount = await billing.OutstandingAsync(user.CustomerId(), ct), currency = "LKR" });
        var admin = app.MapGroup("/api/v1/admin/bills").RequireAuthorization(p => p.RequireRole("Administrator"));
        admin.MapPost("/generate", (GenerateBill input, HttpContext http, BillingService billing, CancellationToken ct) => billing.GenerateAsync(input, http.TraceIdentifier, ct));
        admin.MapPost("/review-due", async (int? limit, HttpContext http, BillingService billing, CancellationToken ct) =>
            new { reviewed = await billing.ReviewDueAsync(limit, http.TraceIdentifier, ct) });
        var internalApi = app.MapGroup("/internal/v1").RequireAuthorization(ServiceHosting.Internal);
        internalApi.MapGet("/bills/{id:guid}/payment-details", (Guid id, BillingService billing, CancellationToken ct) => billing.PaymentDetailsAsync(id, ct));
        if (!Broker.Enabled(app.Configuration) && app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("Demo:IntegrationEndpoints"))
            internalApi.MapPost("/development/apply-payment", async (MessageEnvelope message, BillingService billing, CancellationToken ct) =>
                new { applied = await billing.ApplyPaymentAsync(message, ct) });
    }
}

