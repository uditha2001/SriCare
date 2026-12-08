using Microsoft.EntityFrameworkCore;
using SriCare.Hosting;

namespace SriCare.PaymentService;

public enum PaymentStatus { Pending, Processing, Succeeded, Failed, Cancelled, AwaitingReconciliation }
public sealed class Payment
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public Guid BillId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "";
    public PaymentStatus Status { get; set; }
    public Guid? GatewayTransactionId { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public string? CheckoutUrl { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
public sealed class PaymentTransaction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PaymentId { get; set; }
    public string TransactionType { get; set; } = "";
    public PaymentStatus Status { get; set; }
    public Guid? ExternalReference { get; set; }
    public string? FailureReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
public sealed class WebhookRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ExternalEventId { get; set; }
    public Guid PaymentId { get; set; }
    public string ProcessingStatus { get; set; } = "";
    public string PayloadHash { get; set; } = "";
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
}
public sealed class PaymentDbContext(DbContextOptions<PaymentDbContext> options) : DbContext(options)
{
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentTransaction> Transactions => Set<PaymentTransaction>();
    public DbSet<WebhookRequest> Webhooks => Set<WebhookRequest>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Payment>(entity =>
        {
            entity.ToTable("payments", table => table.HasCheckConstraint("positive_amount", """ "Amount" > 0 """));
            entity.Property(x => x.Amount).HasPrecision(14, 2);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(x => new { x.CustomerId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.CustomerId, x.CreatedAt });
            entity.HasIndex(x => x.GatewayTransactionId).IsUnique();
            entity.HasIndex(x => x.BillId).IsUnique().HasFilter(""" "Status" IN (0, 1, 2, 5) """);
        });
        model.Entity<PaymentTransaction>(entity =>
        {
            entity.ToTable("transactions");
            entity.HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<WebhookRequest>(entity =>
        {
            entity.ToTable("webhook_requests");
            entity.HasIndex(x => x.ExternalEventId).IsUnique();
            entity.Property(x => x.PayloadHash).HasMaxLength(64);
            entity.HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        });
        OutboxMessage.Configure(model.Entity<OutboxMessage>());
    }
}

