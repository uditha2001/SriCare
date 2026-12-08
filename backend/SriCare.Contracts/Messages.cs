using System.Text.Json;

namespace SriCare.Contracts;

public sealed record MessageEnvelope(Guid MessageId, string MessageType, int MessageVersion,
    DateTimeOffset OccurredAt, string CorrelationId, JsonElement Payload)
{
    public static MessageEnvelope Create<T>(string type, string correlationId, T value) =>
        new(Guid.NewGuid(), type, 1, DateTimeOffset.UtcNow, correlationId, JsonSerializer.SerializeToElement(value));
}

public static class MessageTypes
{
    public const string SendOtp = "SendOtp";
    public const string SendPasswordResetNotification = "SendPasswordResetNotification";
    public const string CustomerRegistered = "CustomerRegistered";
    public const string BillGenerated = "BillGenerated";
    public const string BillPaymentReminder = "BillPaymentReminder";
    public const string BillOverdue = "BillOverdue";
    public const string PaymentCompleted = "PaymentCompleted";
    public const string PaymentFailed = "PaymentFailed";
    public const string BillPaymentApplied = "BillPaymentApplied";
    public const string SubscriptionActivated = "SubscriptionActivated";
    public const string SubscriptionDeactivated = "SubscriptionDeactivated";
    public const string SubscriptionActivationFailed = "SubscriptionActivationFailed";
    public const string ServiceDisconnectionWarning = "ServiceDisconnectionWarning";
    public const string ServiceDisconnected = "ServiceDisconnected";
    public const string ServiceIssueReported = "ServiceIssueReported";
}

public sealed record CustomerContact(Guid CustomerId, string FirstName, string LastName, string Email, string? MobileNumber);
public sealed record SubscriberDetails(Guid SubscriberId, Guid CustomerId, string MobileNumber, string AccountNumber, bool Eligible);
public sealed record VerifySubscriber(string MobileNumber);
public sealed record VerifyOwnership(Guid CustomerId, Guid SubscriberId);
public sealed record BillingAccount(Guid CustomerId, Guid SubscriberId, string MobileNumber);
public sealed record BillDetails(Guid BillId, Guid CustomerId, decimal OutstandingAmount, string Currency, bool Payable);
public sealed record CustomerEvent(Guid CustomerId, string Reference);
public sealed record AuthenticationNotice(Guid CustomerId, string Recipient, string ProtectedContent, DateTimeOffset ExpiresAt);
public sealed record PaymentCompleted(Guid PaymentId, Guid CustomerId, Guid BillId, decimal Amount, string Currency);
public sealed record ProvisioningRequest(string MobileNumber, string ProvisioningCode, Guid OperationId, string CorrelationId);
public sealed record ProvisioningResult(Guid ExternalOperationId, string Status, string Message);
public sealed record GatewayRequest(Guid PaymentId, decimal Amount, string Currency, string CorrelationId);
public sealed record GatewaySession(Guid PaymentId, Guid TransactionId, string Status, decimal Amount, string Currency, string CheckoutUrl);
public sealed record GatewayWebhook(Guid EventId, Guid PaymentId, Guid TransactionId, string Status, decimal Amount, string Currency);

public static class DemoData
{
    public static readonly Guid CustomerOne = Guid.Parse("10000000-0000-4000-8000-000000000001");
    public static readonly Guid CustomerTwo = Guid.Parse("10000000-0000-4000-8000-000000000002");
    public static readonly Guid CustomerThree = Guid.Parse("10000000-0000-4000-8000-000000000003");
    public static readonly Guid CustomerFour = Guid.Parse("10000000-0000-4000-8000-000000000004");
    public static readonly Guid SubscriberOne = Guid.Parse("20000000-0000-4000-8000-000000000001");
    public static readonly Guid SubscriberTwo = Guid.Parse("20000000-0000-4000-8000-000000000002");
    public static readonly Guid SubscriberThree = Guid.Parse("20000000-0000-4000-8000-000000000003");
    public static readonly Guid SubscriberFour = Guid.Parse("20000000-0000-4000-8000-000000000004");
    public static readonly Guid SubscriberFive = Guid.Parse("20000000-0000-4000-8000-000000000005");
}
