using Microsoft.EntityFrameworkCore;
using SriCare.CoreService.Modules.Billing;
using SriCare.CoreService.Modules.Catalog;
using SriCare.CoreService.Modules.Subscription;
using SriCare.Hosting;

namespace SriCare.CoreService;

public sealed class CoreDbContext(DbContextOptions<CoreDbContext> options) : DbContext(options)
{
    public DbSet<ServiceCategory> Categories => Set<ServiceCategory>();
    public DbSet<ServiceProduct> Products => Set<ServiceProduct>();
    public DbSet<SubscriptionRecord> Subscriptions => Set<SubscriptionRecord>();
    public DbSet<SubscriptionOperation> Operations => Set<SubscriptionOperation>();
    public DbSet<SubscriptionHistory> History => Set<SubscriptionHistory>();
    public DbSet<Bill> Bills => Set<Bill>();
    public DbSet<BillItem> Items => Set<BillItem>();
    public DbSet<AppliedPayment> AppliedPayments => Set<AppliedPayment>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        OutboxMessage.Configure(model.Entity<OutboxMessage>(), "integration");
        model.Entity<ServiceCategory>(entity =>
        {
            entity.ToTable("categories", "catalog");
            entity.Property(x => x.Name).HasMaxLength(120);
            entity.HasIndex(x => x.Name).IsUnique();
        });
        model.Entity<ServiceProduct>(entity =>
        {
            entity.ToTable("products", "catalog");
            entity.Property(x => x.Price).HasPrecision(14, 2);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.ProvisioningCode).HasMaxLength(64);
            entity.HasIndex(x => x.ProvisioningCode).IsUnique();
            entity.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<SubscriptionRecord>(entity =>
        {
            entity.ToTable("subscriptions", "subscription");
            entity.Property(x => x.AgreedPrice).HasPrecision(14, 2);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.CustomerId, x.CreatedAt });
            entity.HasIndex(x => new { x.SubscriberId, x.ActivatedAt });
            entity.HasIndex(x => new { x.SubscriberId, x.ServiceProductId }).IsUnique()
                .HasFilter(""" "Status" IN (0, 2) OR ("Status" = 1 AND NOT "Repeatable") """);
            entity.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ServiceProductId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<SubscriptionOperation>(entity =>
        {
            entity.ToTable("operations", "subscription");
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasOne(x => x.Subscription).WithMany().HasForeignKey(x => x.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<SubscriptionHistory>(entity =>
        {
            entity.ToTable("history", "subscription");
            entity.HasIndex(x => new { x.SubscriptionId, x.CreatedAt });
            entity.HasOne<SubscriptionRecord>().WithMany().HasForeignKey(x => x.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<Bill>(entity =>
        {
            entity.ToTable("bills", "billing", table => table.HasCheckConstraint("amounts_consistent",
                """ "TotalAmount" >= 0 AND "PaidAmount" >= 0 AND "OutstandingAmount" >= 0 AND "TotalAmount" = "PaidAmount" + "OutstandingAmount" """));
            entity.Property(x => x.TotalAmount).HasPrecision(14, 2);
            entity.Property(x => x.PaidAmount).HasPrecision(14, 2);
            entity.Property(x => x.OutstandingAmount).HasPrecision(14, 2);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.HasIndex(x => x.BillNumber).IsUnique();
            entity.HasIndex(x => new { x.SubscriberId, x.BillingPeriodStart }).IsUnique();
            entity.HasIndex(x => new { x.CustomerId, x.BillingPeriodStart });
            entity.HasIndex(x => x.DueDate).HasFilter(""" "OutstandingAmount" > 0 """);
            entity.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.BillId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<BillItem>(entity =>
        {
            entity.ToTable("items", "billing");
            entity.Property(x => x.UnitPrice).HasPrecision(14, 2);
            entity.Property(x => x.TotalAmount).HasPrecision(14, 2);
        });
        model.Entity<AppliedPayment>(entity =>
        {
            entity.ToTable("applied_payments", "billing");
            entity.Property(x => x.Amount).HasPrecision(14, 2);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.HasIndex(x => x.PaymentId).IsUnique();
            entity.HasIndex(x => x.MessageId).IsUnique();
            entity.HasOne<Bill>().WithMany().HasForeignKey(x => x.BillId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}

