using Microsoft.EntityFrameworkCore;
using SriCare.Contracts;
using SriCare.Hosting;

namespace SriCare.CoreService.Modules.Subscription;

public sealed class SubscriptionService(CoreDbContext db, ICustomerServiceClient customers,
    IProvisioningClient provisioning, TimeProvider clock, ILogger<SubscriptionService> logger)
{
    public async Task<Page<SubscriptionView>> ListAsync(Guid customer, int? offset, int? limit, CancellationToken ct)
    {
        var page = ServiceHosting.Pagination(offset, limit);
        var rows = await db.Subscriptions.AsNoTracking().Where(x => x.CustomerId == customer)
            .OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Skip(page.Offset).Take(page.Limit).ToListAsync(ct);
        return new(rows.Select(View).ToArray(), page.Offset, page.Limit);
    }

    public async Task<SubscriptionView> GetAsync(Guid customer, Guid id, CancellationToken ct) =>
        View(await FindAsync(customer, id, ct));

    public async Task<Page<SubscriptionHistory>> HistoryAsync(Guid customer, Guid id, int? offset, int? limit, CancellationToken ct)
    {
        await FindAsync(customer, id, ct);
        var page = ServiceHosting.Pagination(offset, limit);
        return new(await db.History.Where(x => x.SubscriptionId == id).OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
            .Skip(page.Offset).Take(page.Limit).ToListAsync(ct), page.Offset, page.Limit);
    }

    public async Task<OperationView> ActivateAsync(Guid customer, ActivateSubscription input, string correlation, CancellationToken ct)
    {
        var subscriber = await customers.VerifyOwnershipAsync(customer, input.SubscriberId, ct);
        if (subscriber is not { Eligible: true } || subscriber.CustomerId != customer || subscriber.SubscriberId != input.SubscriberId)
            throw ApiException.Missing();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var activationKey = $"{input.SubscriberId:D}:{input.ServiceProductId:D}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({activationKey}, 0))", ct);
        var product = await db.Products.SingleOrDefaultAsync(x => x.Id == input.ServiceProductId &&
            x.IsActive && x.Category.IsActive, ct) ?? throw ApiException.Missing();
        var now = clock.GetUtcNow();
        var expired = await db.Subscriptions.Where(x => x.SubscriberId == input.SubscriberId &&
            x.ServiceProductId == product.Id && x.Status == SubscriptionStatus.Active && x.ExpiresAt <= now).ToListAsync(ct);
        foreach (var past in expired) Change(past, SubscriptionStatus.Inactive, "Product validity ended");
        if (expired.Count > 0) await db.SaveChangesAsync(ct);
        if (await db.Subscriptions.AnyAsync(x => x.SubscriberId == input.SubscriberId && x.ServiceProductId == product.Id &&
            (x.Status == SubscriptionStatus.PendingActivation || x.Status == SubscriptionStatus.PendingDeactivation ||
             x.Status == SubscriptionStatus.Active && (!product.Repeatable || !x.Repeatable)), ct))
            throw ApiException.Conflict("The subscriber already has an active or pending subscription for this service.");

        var row = new SubscriptionRecord
        {
            Id = Guid.NewGuid(), CustomerId = customer, SubscriberId = input.SubscriberId, ServiceProductId = product.Id,
            AgreedPrice = product.Price, ProductName = product.Name, Currency = product.Currency, BillingType = product.BillingType,
            ProvisioningCode = product.ProvisioningCode, Repeatable = product.Repeatable, ValidityDays = product.ValidityDays
        };
        db.Subscriptions.Add(row);
        AddHistory(row.Id, null, row.Status, "Activation requested");
        var op = AddOperation(row, OperationType.Activation, correlation, subscriber.MobileNumber);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await SendAsync(row, op, false, ct);
    }

    public async Task<OperationView> DeactivateAsync(Guid customer, Guid id, string correlation, CancellationToken ct)
    {
        var row = await FindAsync(customer, id, ct);
        if (row.Status != SubscriptionStatus.Active) throw ApiException.Conflict("Only active subscriptions can be deactivated.");
        var subscriber = await customers.VerifyOwnershipAsync(customer, row.SubscriberId, ct);
        if (subscriber is null || subscriber.CustomerId != customer || subscriber.SubscriberId != row.SubscriberId)
            throw ApiException.Missing();
        Change(row, SubscriptionStatus.PendingDeactivation, "Deactivation requested");
        var op = AddOperation(row, OperationType.Deactivation, correlation, subscriber.MobileNumber);
        await db.SaveChangesAsync(ct);
        return await SendAsync(row, op, false, ct);
    }

    public async Task<OperationView> OperationAsync(Guid customer, Guid id, CancellationToken ct)
    {
        var op = await db.Operations.Include(x => x.Subscription).SingleOrDefaultAsync(x => x.Id == id &&
            x.Subscription.CustomerId == customer, ct) ?? throw ApiException.Missing();
        return View(op);
    }

    public async Task<OperationView> LatestOperationAsync(Guid customer, Guid subscription, CancellationToken ct) =>
        View(await db.Operations.AsNoTracking().Where(x => x.SubscriptionId == subscription && x.Subscription.CustomerId == customer)
            .OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).FirstOrDefaultAsync(ct) ?? throw ApiException.Missing());

    public async Task<OperationView> ReconcileAsync(Guid customer, Guid id, CancellationToken ct)
    {
        var op = await db.Operations.Include(x => x.Subscription).SingleOrDefaultAsync(x => x.Id == id &&
            x.Subscription.CustomerId == customer, ct) ?? throw ApiException.Missing();
        if (op.Status is OperationStatus.Succeeded or OperationStatus.Failed) return View(op);
        return await SendAsync(op.Subscription, op, true, ct);
    }

    private async Task<OperationView> SendAsync(SubscriptionRecord row, SubscriptionOperation op, bool reconcile, CancellationToken ct)
    {
        ProvisioningResult? result = null;
        try
        {
            if (reconcile) result = await provisioning.GetOperationStatusAsync(op.Id, ct);
            if (result is null)
            {
                var request = new ProvisioningRequest(op.MobileNumber, row.ProvisioningCode, op.Id, op.CorrelationId);
                result = op.OperationType == OperationType.Activation ? await provisioning.ActivateAsync(request, ct)
                    : await provisioning.DeactivateAsync(request, ct);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Provisioning operation {OperationId} could not be confirmed ({ErrorType})", op.Id, ex.GetType().Name);
        }

        op.Version = Guid.NewGuid();
        if (result is null || result.ExternalOperationId != op.Id || result.Status is not ("Succeeded" or "Failed"))
        {
            op.Status = OperationStatus.AwaitingReconciliation;
            await db.SaveChangesAsync(ct);
            return View(op);
        }

        var activation = op.OperationType == OperationType.Activation;
        var success = result.Status == "Succeeded";
        op.ExternalOperationId = result.ExternalOperationId;
        op.Status = success ? OperationStatus.Succeeded : OperationStatus.Failed;
        op.FailureReason = success ? null : "Provisioning declined the operation.";
        op.CompletedAt = clock.GetUtcNow();
        op.MobileNumber = "";
        if (success && activation)
        {
            row.ActivatedAt = op.CompletedAt;
            row.ExpiresAt = row.ValidityDays is int days ? row.ActivatedAt.Value.AddDays(days) : null;
            Change(row, SubscriptionStatus.Active, "Provisioning confirmed activation");
            Event(MessageTypes.SubscriptionActivated);
        }
        else if (success)
        {
            row.DeactivatedAt = op.CompletedAt;
            Change(row, SubscriptionStatus.Inactive, "Provisioning confirmed deactivation");
            Event(MessageTypes.SubscriptionDeactivated);
        }
        else if (activation)
        {
            Change(row, SubscriptionStatus.Failed, "Provisioning declined activation");
            Event(MessageTypes.SubscriptionActivationFailed);
        }
        else Change(row, SubscriptionStatus.Active, "Provisioning declined deactivation");

        await db.SaveChangesAsync(ct);
        return View(op);

        void Event(string type) => db.Outbox.Add(OutboxMessage.From(MessageEnvelope.Create(type,
            op.CorrelationId, new CustomerEvent(row.CustomerId, row.Id.ToString("D")))));
    }

    private SubscriptionOperation AddOperation(SubscriptionRecord row, OperationType type, string correlation, string mobile)
    {
        var op = new SubscriptionOperation
        {
            Id = Guid.NewGuid(), SubscriptionId = row.Id, SubscriberId = row.SubscriberId, OperationType = type,
            Status = OperationStatus.Pending, CorrelationId = correlation, MobileNumber = mobile
        };
        db.Operations.Add(op);
        return op;
    }

    private void Change(SubscriptionRecord row, SubscriptionStatus next, string reason)
    {
        AddHistory(row.Id, row.Status, next, reason);
        row.Status = next;
        row.UpdatedAt = clock.GetUtcNow();
        row.Version = Guid.NewGuid();
    }

    private void AddHistory(Guid id, SubscriptionStatus? previous, SubscriptionStatus next, string reason) =>
        db.History.Add(new SubscriptionHistory
        {
            Id = Guid.NewGuid(), SubscriptionId = id, PreviousStatus = previous, NewStatus = next,
            Reason = reason, CreatedAt = clock.GetUtcNow()
        });

    private async Task<SubscriptionRecord> FindAsync(Guid customer, Guid id, CancellationToken ct) =>
        await db.Subscriptions.SingleOrDefaultAsync(x => x.Id == id && x.CustomerId == customer, ct) ?? throw ApiException.Missing();

    private static SubscriptionView View(SubscriptionRecord x) => new(x.Id, x.SubscriberId, x.ServiceProductId, x.ProductName,
        x.Status, x.AgreedPrice, x.Currency, x.ActivatedAt, x.DeactivatedAt, x.ExpiresAt);
    private static OperationView View(SubscriptionOperation x) => new(x.Id, x.SubscriptionId, x.OperationType, x.Status,
        x.ExternalOperationId, x.FailureReason, x.CreatedAt, x.CompletedAt);
}

