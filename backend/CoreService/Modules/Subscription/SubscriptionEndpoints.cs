using System.Security.Claims;
using SriCare.Hosting;

namespace SriCare.CoreService.Modules.Subscription;

public static class SubscriptionEndpoints
{
    public static void MapSubscriptions(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization(p => p.RequireRole("Customer"));
        api.MapGet("/subscriptions", (ClaimsPrincipal user, int? offset, int? limit, SubscriptionService service, CancellationToken ct) =>
            service.ListAsync(user.CustomerId(), offset, limit, ct));
        api.MapGet("/subscriptions/{id:guid}", (Guid id, ClaimsPrincipal user, SubscriptionService service, CancellationToken ct) =>
            service.GetAsync(user.CustomerId(), id, ct));
        api.MapGet("/subscriptions/{id:guid}/history", (Guid id, ClaimsPrincipal user, int? offset, int? limit, SubscriptionService service, CancellationToken ct) =>
            service.HistoryAsync(user.CustomerId(), id, offset, limit, ct));
        api.MapGet("/subscriptions/{id:guid}/operations/latest", (Guid id, ClaimsPrincipal user, SubscriptionService service, CancellationToken ct) =>
            service.LatestOperationAsync(user.CustomerId(), id, ct));
        api.MapPost("/subscriptions/activate", async (ActivateSubscription input, ClaimsPrincipal user, HttpContext http, SubscriptionService service, CancellationToken ct) =>
            Operation(await service.ActivateAsync(user.CustomerId(), input, http.TraceIdentifier, ct)));
        api.MapPost("/subscriptions/{id:guid}/deactivate", async (Guid id, ClaimsPrincipal user, HttpContext http, SubscriptionService service, CancellationToken ct) =>
            Operation(await service.DeactivateAsync(user.CustomerId(), id, http.TraceIdentifier, ct)));
        api.MapGet("/subscription-operations/{id:guid}", (Guid id, ClaimsPrincipal user, SubscriptionService service, CancellationToken ct) =>
            service.OperationAsync(user.CustomerId(), id, ct));
        api.MapPost("/subscription-operations/{id:guid}/reconcile", async (Guid id, ClaimsPrincipal user, SubscriptionService service, CancellationToken ct) =>
            Operation(await service.ReconcileAsync(user.CustomerId(), id, ct)));
    }

    private static IResult Operation(OperationView operation) => operation.Status switch
    {
        OperationStatus.AwaitingReconciliation or OperationStatus.Pending =>
            Results.Accepted($"/api/v1/subscription-operations/{operation.Id}", operation),
        OperationStatus.Failed => Results.Json(operation, statusCode: 422),
        _ => Results.Ok(operation)
    };
}

