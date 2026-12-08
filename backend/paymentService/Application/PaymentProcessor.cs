using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SriCare.Contracts;
using SriCare.Hosting;

namespace SriCare.PaymentService;

public sealed record InitiatePayment(Guid BillId);
public sealed record PaymentView(Guid Id, Guid BillId, decimal Amount, string Currency, PaymentStatus Status,
    string? CheckoutUrl, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt);

public sealed class PaymentProcessor(PaymentDbContext db, IBillingServiceClient billing, IPaymentGateway gateway,
    TimeProvider clock, ILogger<PaymentProcessor> logger)
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private DateTimeOffset Now => clock.GetUtcNow();

    public async Task<PaymentView> InitiateAsync(Guid customer, InitiatePayment input, string key, string correlation, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            throw ApiException.Invalid("Supply a valid Idempotency-Key header.");
        var payment = await db.Payments.SingleOrDefaultAsync(x => x.CustomerId == customer && x.IdempotencyKey == key, ct);
        if (payment is not null)
        {
            if (payment.BillId != input.BillId) throw ApiException.Conflict("Idempotency key belongs to another bill.");
            return await EnsureSessionAsync(payment, correlation, ct);
        }

        var bill = await billing.GetPaymentDetailsAsync(input.BillId, ct);
        if (bill is null || bill.BillId != input.BillId || bill.CustomerId != customer) throw ApiException.Missing();
        if (!bill.Payable || bill.OutstandingAmount <= 0 || bill.Currency != "LKR")
            throw ApiException.Conflict("The bill is not payable.");

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await LockAsync($"bill:{bill.BillId:D}", ct);
            payment = await db.Payments.SingleOrDefaultAsync(x => x.CustomerId == customer && x.IdempotencyKey == key, ct);
            if (payment is null)
            {
                if (await db.Payments.AnyAsync(x => x.BillId == bill.BillId && x.Status != PaymentStatus.Failed &&
                    x.Status != PaymentStatus.Cancelled, ct))
                    throw ApiException.Conflict("A payment is already in progress or has succeeded for this bill.");
                payment = new Payment
                {
                    Id = Guid.NewGuid(), CustomerId = customer, BillId = bill.BillId, Amount = bill.OutstandingAmount,
                    Currency = bill.Currency, IdempotencyKey = key, CreatedAt = Now, UpdatedAt = Now
                };
                db.Payments.Add(payment);
                Track(payment, "Initiated");
                await db.SaveChangesAsync(ct);
            }
            else if (payment.BillId != input.BillId)
                throw ApiException.Conflict("Idempotency key belongs to another bill.");
            await transaction.CommitAsync(ct);
        }
        return await EnsureSessionAsync(payment, correlation, ct);
    }

    public async Task<Page<PaymentView>> ListAsync(Guid customer, int? offset, int? limit, CancellationToken ct)
    {
        var page = ServiceHosting.Pagination(offset, limit);
        var rows = await db.Payments.AsNoTracking().Where(x => x.CustomerId == customer)
            .OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Skip(page.Offset).Take(page.Limit).ToListAsync(ct);
        return new(rows.Select(View).ToArray(), page.Offset, page.Limit);
    }

    public async Task<PaymentView> GetAsync(Guid customer, Guid id, CancellationToken ct) =>
        View(await db.Payments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.CustomerId == customer, ct)
            ?? throw ApiException.Missing());

    public async Task<PaymentView> ReconcileAsync(Guid customer, Guid id, string correlation, CancellationToken ct)
    {
        var payment = await db.Payments.SingleOrDefaultAsync(x => x.Id == id && x.CustomerId == customer, ct)
            ?? throw ApiException.Missing();
        return await EnsureSessionAsync(payment, correlation, ct);
    }

    public async Task<bool> ProcessWebhookAsync(byte[] raw, string signature, string correlation, CancellationToken ct)
    {
        if (!gateway.ValidateWebhookSignature(raw, signature)) throw new ApiException(401, "Webhook signature is invalid.");
        GatewayWebhook webhook;
        try { webhook = JsonSerializer.Deserialize<GatewayWebhook>(raw, WebJson) ?? throw new JsonException(); }
        catch (JsonException) { throw ApiException.Invalid("Webhook body is invalid."); }
        if (webhook.EventId == Guid.Empty || webhook.TransactionId == Guid.Empty || webhook.PaymentId == Guid.Empty ||
            webhook.Amount <= 0 || decimal.Round(webhook.Amount, 2) != webhook.Amount ||
            !TryTerminal(webhook.Status, out var status))
            throw ApiException.Invalid("Webhook contains invalid payment details.");

        var hash = Convert.ToHexString(SHA256.HashData(raw));
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync($"payment:{webhook.PaymentId:D}", ct);
        var duplicate = await db.Webhooks.SingleOrDefaultAsync(x => x.ExternalEventId == webhook.EventId, ct);
        if (duplicate is not null)
        {
            if (duplicate.PayloadHash != hash) throw ApiException.Conflict("Webhook event identifier has different content.");
            return false;
        }
        var payment = await db.Payments.SingleOrDefaultAsync(x => x.Id == webhook.PaymentId, ct) ?? throw ApiException.Missing();
        if (payment.Amount != webhook.Amount || payment.Currency != webhook.Currency ||
            payment.GatewayTransactionId is Guid transactionId && transactionId != webhook.TransactionId)
            throw ApiException.Conflict("Webhook details do not match the payment.");
        if (payment.GatewayTransactionId is null)
        {
            // A callback can arrive before the session-creation response is committed.
            var session = await gateway.GetPaymentStatusAsync(payment.Id, ct);
            if (session is null || session.PaymentId != payment.Id || session.TransactionId != webhook.TransactionId ||
                session.Amount != payment.Amount || session.Currency != payment.Currency || session.Status != webhook.Status)
                throw ApiException.Conflict("The gateway session does not confirm the webhook details.");
        }
        if (payment.CompletedAt is not null && payment.Status != status)
            throw ApiException.Conflict("The payment already has a different terminal status.");

        db.Webhooks.Add(new WebhookRequest
        {
            ExternalEventId = webhook.EventId, PaymentId = payment.Id, PayloadHash = hash,
            ProcessingStatus = "Processed", ReceivedAt = Now, ProcessedAt = Now
        });
        if (payment.CompletedAt is null)
            Complete(payment, webhook.TransactionId, status, correlation);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    private async Task<PaymentView> EnsureSessionAsync(Payment payment, string correlation, CancellationToken ct)
    {
        if (payment.CompletedAt is not null) return View(payment);

        GatewaySession? session = null;
        try
        {
            session = await gateway.GetPaymentStatusAsync(payment.Id, ct);
            if (session is null && payment.GatewayTransactionId is null)
                session = await gateway.CreatePaymentAsync(new GatewayRequest(payment.Id, payment.Amount, payment.Currency, correlation), ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Gateway session for payment {PaymentId} could not be confirmed ({ErrorType})", payment.Id, ex.GetType().Name);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync($"payment:{payment.Id:D}", ct);
        await db.Entry(payment).ReloadAsync(ct);
        if (payment.CompletedAt is not null) return View(payment);
        if (session is not null && session.PaymentId == payment.Id && session.TransactionId != Guid.Empty &&
            (payment.GatewayTransactionId is null || payment.GatewayTransactionId == session.TransactionId) &&
            session.Amount == payment.Amount && session.Currency == payment.Currency &&
            Uri.TryCreate(session.CheckoutUrl, UriKind.Absolute, out var checkout) &&
            checkout.Scheme is "http" or "https")
        {
            payment.GatewayTransactionId = session.TransactionId;
            if (TryTerminal(session.Status, out var terminal))
                Complete(payment, session.TransactionId, terminal, correlation);
            else if (session.Status == "Processing" && payment.CheckoutUrl is null)
            {
                payment.CheckoutUrl = session.CheckoutUrl;
                payment.Status = PaymentStatus.Processing;
                Track(payment, "Gateway session created");
            }
        }
        if (payment.Status == PaymentStatus.Pending)
        {
            payment.Status = PaymentStatus.AwaitingReconciliation;
            Track(payment, "Gateway session pending confirmation");
        }
        payment.UpdatedAt = Now;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return View(payment);
    }

    private void Complete(Payment payment, Guid transactionId, PaymentStatus status, string correlation)
    {
        payment.GatewayTransactionId = transactionId;
        payment.Status = status;
        payment.UpdatedAt = Now;
        payment.CompletedAt = payment.UpdatedAt;
        Track(payment, "Gateway result", status == PaymentStatus.Succeeded ? null : status.ToString());
        var message = status == PaymentStatus.Succeeded
            ? MessageEnvelope.Create(MessageTypes.PaymentCompleted, correlation,
                new PaymentCompleted(payment.Id, payment.CustomerId, payment.BillId, payment.Amount, payment.Currency))
            : MessageEnvelope.Create(MessageTypes.PaymentFailed, correlation, new CustomerEvent(payment.CustomerId, payment.Id.ToString("D")));
        db.Outbox.Add(OutboxMessage.From(message));
    }

    private static bool TryTerminal(string? value, out PaymentStatus status)
    {
        status = value switch
        {
            "Succeeded" => PaymentStatus.Succeeded,
            "Failed" => PaymentStatus.Failed,
            "Cancelled" => PaymentStatus.Cancelled,
            _ => PaymentStatus.Pending
        };
        return status != PaymentStatus.Pending;
    }

    private void Track(Payment payment, string type, string? failure = null) =>
        db.Transactions.Add(new PaymentTransaction
        {
            PaymentId = payment.Id, TransactionType = type, Status = payment.Status,
            ExternalReference = payment.GatewayTransactionId, FailureReason = failure, CreatedAt = Now
        });

    private Task LockAsync(string key, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);

    private static PaymentView View(Payment x) => new(x.Id, x.BillId, x.Amount, x.Currency, x.Status,
        x.Status == PaymentStatus.Processing ? x.CheckoutUrl : null, x.CreatedAt, x.CompletedAt);
}

