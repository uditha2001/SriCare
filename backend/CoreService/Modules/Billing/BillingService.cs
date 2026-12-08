using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SriCare.Contracts;
using SriCare.CoreService.Modules.Catalog;
using SriCare.Hosting;

namespace SriCare.CoreService.Modules.Billing;

public enum BillStatus { Unpaid, PartiallyPaid, Paid, Overdue, Cancelled }
public sealed class Bill
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public Guid SubscriberId { get; set; }
    public string BillNumber { get; set; } = "";
    public DateOnly BillingPeriodStart { get; set; }
    public DateOnly BillingPeriodEnd { get; set; }
    public DateOnly IssueDate { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal OutstandingAmount { get; set; }
    public string Currency { get; set; } = "LKR";
    public BillStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<BillItem> Items { get; set; } = [];
    public DateTimeOffset? ReminderSentAt { get; set; }
    public DateTimeOffset? OverdueNoticeAt { get; set; }
    public DateTimeOffset? DisconnectionWarningAt { get; set; }
}
public sealed class BillItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BillId { get; set; }
    public string Description { get; set; } = "";
    public int Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
    public decimal TotalAmount { get; set; }
}
public sealed class AppliedPayment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BillId { get; set; }
    public Guid PaymentId { get; set; }
    public Guid MessageId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "";
    public DateTimeOffset AppliedAt { get; set; }
}
public sealed record GenerateBill(Guid CustomerId, Guid SubscriberId, DateOnly Month);
public sealed record BillItemView(Guid Id, string Description, int Quantity, decimal UnitPrice, decimal TotalAmount);
public sealed record BillView(Guid Id, Guid SubscriberId, string BillNumber, DateOnly BillingPeriodStart,
    DateOnly BillingPeriodEnd, DateOnly IssueDate, DateOnly DueDate, decimal TotalAmount, decimal PaidAmount,
    decimal OutstandingAmount, string Currency, BillStatus Status, IReadOnlyList<BillItemView>? Items);

public sealed class BillingService(CoreDbContext db, ICustomerServiceClient customers, TimeProvider clock)
{
    private DateTimeOffset Now => clock.GetUtcNow();
    private DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);
    private static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    public async Task<Page<BillView>> ListAsync(Guid customer, string? range, int? offset, int? limit, CancellationToken ct, bool payableOnly = false)
    {
        var page = ServiceHosting.Pagination(offset, limit);
        var month = MonthOf(Today);
        var rows = db.Bills.AsNoTracking().Where(x => x.CustomerId == customer);
        rows = range switch
        {
            "current" => rows.Where(x => x.BillingPeriodStart == month),
            "history" => rows.Where(x => x.BillingPeriodStart < month),
            _ => rows
        };
        if (payableOnly) rows = rows.Where(x => x.OutstandingAmount > 0 && x.Status != BillStatus.Cancelled);
        var ordered = payableOnly ? rows.OrderBy(x => x.DueDate) : rows.OrderByDescending(x => x.BillingPeriodStart);
        return new((await ordered.ThenBy(x => x.Id)
            .Skip(page.Offset).Take(page.Limit).ToListAsync(ct)).Select(x => View(x, false)).ToArray(), page.Offset, page.Limit);
    }

    public async Task<BillView> GetAsync(Guid customer, Guid id, CancellationToken ct) =>
        View(await db.Bills.AsNoTracking().Include(x => x.Items).SingleOrDefaultAsync(x => x.Id == id &&
            x.CustomerId == customer, ct) ?? throw ApiException.Missing(), true);

    public async Task<decimal> OutstandingAsync(Guid customer, CancellationToken ct) =>
        await db.Bills.Where(x => x.CustomerId == customer && x.Status != BillStatus.Cancelled)
            .SumAsync(x => x.OutstandingAmount, ct);

    public async Task<BillDetails> PaymentDetailsAsync(Guid id, CancellationToken ct)
    {
        var row = await db.Bills.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiException.Missing();
        return new(id, row.CustomerId, row.OutstandingAmount, row.Currency,
            row.Status != BillStatus.Cancelled && row.OutstandingAmount > 0);
    }

    public async Task<BillView> GenerateAsync(GenerateBill request, string correlation, CancellationToken ct)
    {
        var start = MonthOf(request.Month);
        if (start.Year < 2000 || start > MonthOf(Today)) throw ApiException.Invalid("Supply a valid billing month.");
        var subscriber = await customers.VerifyOwnershipAsync(request.CustomerId, request.SubscriberId, ct);
        if (subscriber is not { Eligible: true } || subscriber.CustomerId != request.CustomerId ||
            subscriber.SubscriberId != request.SubscriberId) throw ApiException.Missing();
        var end = start.AddMonths(1);
        var startUtc = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var endUtc = new DateTimeOffset(end.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync($"{request.SubscriberId:D}:{start:yyyy-MM-dd}", ct);
        var existing = await db.Bills.Include(x => x.Items).SingleOrDefaultAsync(x => x.SubscriberId == request.SubscriberId &&
            x.BillingPeriodStart == start, ct);
        if (existing is not null) return View(existing, true);

        var charges = await db.Subscriptions.Where(x => x.SubscriberId == request.SubscriberId &&
            x.CustomerId == request.CustomerId && x.ActivatedAt < endUtc &&
            (x.BillingType == BillingType.OneTime ? x.ActivatedAt >= startUtc :
                (x.DeactivatedAt == null || x.DeactivatedAt > startUtc) && (x.ExpiresAt == null || x.ExpiresAt > startUtc)))
            .Select(x => new { x.ProductName, x.AgreedPrice }).ToListAsync(ct);
        var bill = NewBill(request.CustomerId, request.SubscriberId, start, Today, Now);
        // The prototype uses a flat usage charge instead of a metered usage feed.
        bill.Items.Add(Item("Monthly usage", 150m));
        bill.Items.AddRange(charges.Select(x => Item(x.ProductName, x.AgreedPrice)));
        bill.TotalAmount = bill.OutstandingAmount = bill.Items.Sum(x => x.TotalAmount);
        db.Bills.Add(bill);
        AddEvent(bill, MessageTypes.BillGenerated, correlation);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return View(bill, true);
    }

    public async Task<bool> ApplyPaymentAsync(MessageEnvelope message, CancellationToken ct)
    {
        if (message.MessageId == Guid.Empty || message.MessageType != MessageTypes.PaymentCompleted || message.MessageVersion != 1)
            throw ApiException.Invalid("Unsupported payment message.");
        var payment = message.Payload.Deserialize<PaymentCompleted>() ?? throw ApiException.Invalid("Payment is missing.");
        if (payment.PaymentId == Guid.Empty || payment.Amount <= 0 || decimal.Round(payment.Amount, 2) != payment.Amount)
            throw ApiException.Invalid("Invalid payment amount or identifier.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(payment.BillId.ToString("D"), ct);
        var bill = await db.Bills.FindAsync([payment.BillId], ct) ?? throw ApiException.Missing();
        if (bill.CustomerId != payment.CustomerId) throw ApiException.Missing();
        var matches = await db.AppliedPayments.Where(x => x.PaymentId == payment.PaymentId ||
            x.MessageId == message.MessageId).ToListAsync(ct);
        if (matches.Count > 0)
        {
            if (matches.Any(x => x.BillId != bill.Id || x.PaymentId != payment.PaymentId ||
                x.Currency != payment.Currency || x.Amount != payment.Amount))
                throw ApiException.Conflict("The payment identifier was used with a different payload.");
            return false;
        }
        if (bill.Status == BillStatus.Cancelled || payment.Currency != bill.Currency || payment.Amount > bill.OutstandingAmount)
            throw ApiException.Conflict("The payment does not match the payable bill balance or currency.");
        bill.PaidAmount += payment.Amount;
        bill.OutstandingAmount -= payment.Amount;
        bill.Status = bill.OutstandingAmount == 0 ? BillStatus.Paid : bill.DueDate < Today ? BillStatus.Overdue : BillStatus.PartiallyPaid;
        bill.UpdatedAt = Now;
        db.AppliedPayments.Add(new AppliedPayment
        {
            BillId = bill.Id, PaymentId = payment.PaymentId, MessageId = message.MessageId, Currency = payment.Currency,
            Amount = payment.Amount, AppliedAt = Now
        });
        AddEvent(bill, MessageTypes.BillPaymentApplied, message.CorrelationId);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<int> ReviewDueAsync(int? limit, string correlation, CancellationToken ct)
    {
        var page = ServiceHosting.Pagination(null, limit);
        var today = Today;
        var dueSoon = today.AddDays(5);
        var disconnect = today.AddDays(-30);
        var ids = await db.Bills.AsNoTracking().Where(x => x.OutstandingAmount > 0 && x.Status != BillStatus.Cancelled &&
            ((x.DueDate >= today && x.DueDate <= dueSoon && x.ReminderSentAt == null) ||
             (x.DueDate < today && x.OverdueNoticeAt == null) ||
             (x.DueDate <= disconnect && x.DisconnectionWarningAt == null)))
            .OrderBy(x => x.DueDate).ThenBy(x => x.Id).Select(x => x.Id).Take(page.Limit).ToListAsync(ct);
        var reviewed = 0;
        foreach (var id in ids)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await LockAsync(id.ToString("D"), ct);
            var bill = await db.Bills.AsNoTracking().SingleAsync(x => x.Id == id, ct);
            if (bill.OutstandingAmount <= 0 || bill.Status == BillStatus.Cancelled) continue;
            db.Attach(bill);
            if (bill.DueDate < today)
            {
                bill.Status = BillStatus.Overdue;
                if (bill.OverdueNoticeAt is null)
                {
                    bill.OverdueNoticeAt = Now;
                    AddEvent(bill, MessageTypes.BillOverdue, correlation);
                }
                if (bill.DueDate <= disconnect && bill.DisconnectionWarningAt is null)
                {
                    bill.DisconnectionWarningAt = Now;
                    AddEvent(bill, MessageTypes.ServiceDisconnectionWarning, correlation);
                }
            }
            else if (bill.ReminderSentAt is null)
            {
                bill.ReminderSentAt = Now;
                AddEvent(bill, MessageTypes.BillPaymentReminder, correlation);
            }
            bill.UpdatedAt = Now;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            reviewed++;
        }
        return reviewed;
    }

    private Task LockAsync(string key, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);

    private void AddEvent(Bill bill, string type, string correlation) =>
        db.Outbox.Add(OutboxMessage.From(MessageEnvelope.Create(type, correlation, new CustomerEvent(bill.CustomerId, bill.BillNumber))));

    internal static Bill NewBill(Guid customer, Guid subscriber, DateOnly start, DateOnly issue, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(), CustomerId = customer, SubscriberId = subscriber, BillNumber = $"SC-{start:yyyyMM}-{subscriber:N}",
        BillingPeriodStart = start, BillingPeriodEnd = start.AddMonths(1).AddDays(-1),
        IssueDate = issue, DueDate = issue.AddDays(21), CreatedAt = now, UpdatedAt = now
    };

    internal static BillItem Item(string description, decimal amount) =>
        new() { Description = description, UnitPrice = amount, TotalAmount = amount };

    private BillView View(Bill x, bool includeItems) => new(x.Id, x.SubscriberId, x.BillNumber, x.BillingPeriodStart,
        x.BillingPeriodEnd, x.IssueDate, x.DueDate, x.TotalAmount, x.PaidAmount, x.OutstandingAmount, x.Currency,
        x.OutstandingAmount > 0 && x.DueDate < Today && x.Status != BillStatus.Cancelled ? BillStatus.Overdue : x.Status,
        includeItems ? x.Items.Select(item => new BillItemView(item.Id, item.Description, item.Quantity,
            item.UnitPrice, item.TotalAmount)).ToArray() : null);
}

