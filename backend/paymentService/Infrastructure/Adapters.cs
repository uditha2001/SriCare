using SriCare.Contracts;
using SriCare.Hosting;

namespace SriCare.PaymentService;

public interface IBillingServiceClient
{
    Task<BillDetails?> GetPaymentDetailsAsync(Guid billId, CancellationToken ct);
}

public sealed class BillingServiceClient(HttpClient http) : IBillingServiceClient
{
    public Task<BillDetails?> GetPaymentDetailsAsync(Guid billId, CancellationToken ct) =>
        http.SendAsync<BillDetails>(HttpMethod.Get, $"/internal/v1/bills/{billId}/payment-details", null, ct);
}

public interface IPaymentGateway
{
    Task<GatewaySession?> CreatePaymentAsync(GatewayRequest request, CancellationToken ct);
    Task<GatewaySession?> GetPaymentStatusAsync(Guid paymentId, CancellationToken ct);
    bool ValidateWebhookSignature(ReadOnlySpan<byte> payload, string signature);
}

public sealed class MockPaymentGatewayAdapter(HttpClient http, WebhookSignatures signatures) : IPaymentGateway
{
    public Task<GatewaySession?> CreatePaymentAsync(GatewayRequest request, CancellationToken ct) =>
        http.SendAsync<GatewaySession>(HttpMethod.Post, "/api/v1/gateway/payments", request, ct);
    public Task<GatewaySession?> GetPaymentStatusAsync(Guid paymentId, CancellationToken ct) =>
        http.SendAsync<GatewaySession>(HttpMethod.Get, $"/api/v1/gateway/payments/{paymentId}", null, ct);
    public bool ValidateWebhookSignature(ReadOnlySpan<byte> payload, string signature) => signatures.Verify(payload, signature);
}

