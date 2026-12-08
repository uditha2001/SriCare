using System.Security.Claims;
using SriCare.Contracts;
using SriCare.Hosting;

namespace SriCare.CustomerService;

public static class CustomerEndpoints
{
    public static void MapCustomers(this WebApplication app)
    {
        var me = app.MapGroup("/api/v1/customers/me").RequireAuthorization(p => p.RequireRole("Customer"));
        me.MapGet("", (ClaimsPrincipal user, CustomerDirectory directory, CancellationToken ct) => directory.ProfileAsync(user.CustomerId(), ct));
        me.MapPut("", (ClaimsPrincipal user, UpdateProfile request, CustomerDirectory directory, CancellationToken ct) => directory.UpdateAsync(user.CustomerId(), request, ct));
        me.MapGet("/subscribers", (ClaimsPrincipal user, int? offset, int? limit, CustomerDirectory directory, CancellationToken ct) => directory.SubscribersAsync(user.CustomerId(), offset, limit, ct));

        var internalApi = app.MapGroup("/internal/v1").RequireAuthorization(ServiceHosting.Internal);
        internalApi.MapGet("/customers/{id:guid}", (Guid id, CustomerDirectory directory, CancellationToken ct) => directory.ContactAsync(id, ct));
        internalApi.MapGet("/subscribers/{id:guid}", (Guid id, CustomerDirectory directory, CancellationToken ct) => directory.SubscriberAsync(id, null, ct));
        internalApi.MapGet("/subscribers/billing-accounts", (int? offset, int? limit, CustomerDirectory directory, CancellationToken ct) =>
            directory.BillingAccountsAsync(offset, limit, ct));
        internalApi.MapPost("/subscribers/verify", (VerifySubscriber request, CustomerDirectory directory, CancellationToken ct) => directory.VerifyAsync(request.MobileNumber, ct));
        internalApi.MapPost("/subscribers/verify-ownership", (VerifyOwnership request, CustomerDirectory directory, CancellationToken ct) => directory.SubscriberAsync(request.SubscriberId, request.CustomerId, ct));

        var admin = app.MapGroup("/api/v1/admin").RequireAuthorization(p => p.RequireRole("Administrator"));
        admin.MapGet("/subscribers/billing-accounts", (int? offset, int? limit, CustomerDirectory directory, CancellationToken ct) =>
            directory.BillingAccountsAsync(offset, limit, ct));
        admin.MapPatch("/customers/{id:guid}/status", async (Guid id, ChangeStatus request, CustomerDirectory directory, CancellationToken ct) =>
        {
            await directory.SetStatusAsync(id, request.Status, false, ct);
            return Results.NoContent();
        });
        admin.MapPatch("/subscribers/{id:guid}/status", async (Guid id, ChangeStatus request, CustomerDirectory directory, CancellationToken ct) =>
        {
            await directory.SetStatusAsync(id, request.Status, true, ct);
            return Results.NoContent();
        });
    }
}

