using SriCare.CoreService.Modules.Catalog;

namespace SriCare.CoreService.Modules.Subscription;

public enum SubscriptionStatus { PendingActivation, Active, PendingDeactivation, Inactive, Failed }
public enum OperationStatus { Pending, Processing, Succeeded, Failed, AwaitingReconciliation }
public enum OperationType { Activation, Deactivation }

public sealed class SubscriptionRecord
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public Guid SubscriberId { get; set; }
    public Guid ServiceProductId { get; set; }
    public ServiceProduct Product { get; set; } = null!;
    public SubscriptionStatus Status { get; set; }
    public decimal AgreedPrice { get; set; }
    public string ProductName { get; set; } = "";
    public string ProvisioningCode { get; set; } = "";
    public string Currency { get; set; } = "LKR";
    public BillingType BillingType { get; set; }
    public bool Repeatable { get; set; }
    public int? ValidityDays { get; set; }
    public DateTimeOffset? ActivatedAt { get; set; }
    public DateTimeOffset? DeactivatedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid Version { get; set; } = Guid.NewGuid();
}

public sealed class SubscriptionOperation
{
    public Guid Id { get; set; }
    public Guid SubscriptionId { get; set; }
    public SubscriptionRecord Subscription { get; set; } = null!;
    public Guid SubscriberId { get; set; }
    public OperationType OperationType { get; set; }
    public OperationStatus Status { get; set; }
    public string CorrelationId { get; set; } = "";
    public Guid? ExternalOperationId { get; set; }
    public string? FailureReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    public string MobileNumber { get; set; } = "";
    public Guid Version { get; set; } = Guid.NewGuid();
}

public sealed class SubscriptionHistory
{
    public Guid Id { get; set; }
    public Guid SubscriptionId { get; set; }
    public SubscriptionStatus? PreviousStatus { get; set; }
    public SubscriptionStatus NewStatus { get; set; }
    public string Reason { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record ActivateSubscription(Guid SubscriberId, Guid ServiceProductId);
public sealed record SubscriptionView(Guid Id, Guid SubscriberId, Guid ServiceProductId, string ProductName,
    SubscriptionStatus Status, decimal AgreedPrice, string Currency, DateTimeOffset? ActivatedAt,
    DateTimeOffset? DeactivatedAt, DateTimeOffset? ExpiresAt);
public sealed record OperationView(Guid Id, Guid SubscriptionId, OperationType OperationType, OperationStatus Status,
    Guid? ExternalOperationId, string? FailureReason, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt);

