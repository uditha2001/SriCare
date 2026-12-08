using Microsoft.EntityFrameworkCore;
using SriCare.Contracts;

namespace SriCare.NotificationService;

public enum NotificationStatus { Pending, Processing, Sent, Failed }
public enum NotificationChannel { Email, Sms, Push }

public sealed class Notification
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public string NotificationType { get; set; } = "";
    public NotificationChannel Channel { get; set; }
    public string Recipient { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Content { get; set; } = "";
    public NotificationStatus Status { get; set; }
    public bool IsRead { get; set; }
    public bool IsSensitive { get; set; }
    public int Priority { get; set; }
    public int AttemptCount { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
}
public sealed class NotificationAttempt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid NotificationId { get; set; }
    public int AttemptNumber { get; set; }
    public NotificationStatus Status { get; set; }
    public string? FailureReason { get; set; }
    public DateTimeOffset AttemptedAt { get; set; }
}
public sealed class NotificationTemplate
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string NotificationType { get; set; } = "";
    public NotificationChannel Channel { get; set; }
    public string SubjectTemplate { get; set; } = "";
    public string ContentTemplate { get; set; } = "";
    public bool IsActive { get; set; } = true;
}
public sealed class ProcessedMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MessageId { get; set; }
    public string MessageType { get; set; } = "";
    public DateTimeOffset ProcessedAt { get; set; }
}

public sealed class NotificationDbContext(DbContextOptions<NotificationDbContext> options) : DbContext(options)
{
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationAttempt> Attempts => Set<NotificationAttempt>();
    public DbSet<NotificationTemplate> Templates => Set<NotificationTemplate>();
    public DbSet<ProcessedMessage> Processed => Set<ProcessedMessage>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Notification>(entity =>
        {
            entity.ToTable("notifications");
            entity.Property(x => x.Recipient).HasMaxLength(254);
            entity.Property(x => x.NotificationType).HasMaxLength(100);
            entity.Property(x => x.LeaseId).IsConcurrencyToken();
            entity.HasIndex(x => new { x.CustomerId, x.CreatedAt });
            entity.HasIndex(x => new { x.Status, x.NextAttemptAt, x.Priority });
            entity.HasIndex(x => x.ExpiresAt);
        });
        model.Entity<NotificationAttempt>(entity =>
        {
            entity.ToTable("notification_attempts");
            entity.HasIndex(x => new { x.NotificationId, x.AttemptNumber }).IsUnique();
            entity.HasOne<Notification>().WithMany().HasForeignKey(x => x.NotificationId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<ProcessedMessage>(entity =>
        {
            entity.ToTable("processed_messages");
            entity.HasIndex(x => x.MessageId).IsUnique();
            entity.Property(x => x.MessageType).HasMaxLength(100);
        });
        model.Entity<NotificationTemplate>(entity =>
        {
            entity.ToTable("notification_templates");
            entity.HasIndex(x => new { x.NotificationType, x.Channel }).IsUnique();
            entity.HasData(DefaultTemplates());
        });
    }

    private static NotificationTemplate[] DefaultTemplates()
    {
        var entries = new (string Type, NotificationChannel Channel, string Subject, string Body)[]
        {
            (MessageTypes.SendOtp, NotificationChannel.Sms, "Registration verification", "Your Sri-Care verification code is {secret}."),
            (MessageTypes.SendPasswordResetNotification, NotificationChannel.Sms, "Password recovery", "Your Sri-Care password reset token is {secret}."),
            (MessageTypes.CustomerRegistered, NotificationChannel.Email, "Welcome to Sri-Care", "Hello {name}, your Sri-Care registration is complete."),
            (MessageTypes.BillGenerated, NotificationChannel.Email, "New Sri Tel bill", "Hello {name}, bill {reference} is ready."),
            (MessageTypes.BillPaymentReminder, NotificationChannel.Email, "Bill payment reminder", "Bill {reference} is due soon."),
            (MessageTypes.BillOverdue, NotificationChannel.Email, "Overdue bill", "Bill {reference} is overdue."),
            (MessageTypes.PaymentCompleted, NotificationChannel.Email, "Payment confirmation", "We received your payment for bill {reference}."),
            (MessageTypes.PaymentFailed, NotificationChannel.Email, "Payment unsuccessful", "Payment {reference} did not complete."),
            (MessageTypes.SubscriptionActivated, NotificationChannel.Push, "Service activated", "Subscription {reference} is active."),
            (MessageTypes.SubscriptionDeactivated, NotificationChannel.Push, "Service deactivated", "Subscription {reference} has been deactivated."),
            (MessageTypes.SubscriptionActivationFailed, NotificationChannel.Push, "Activation unsuccessful", "We could not activate subscription {reference}."),
            (MessageTypes.ServiceDisconnectionWarning, NotificationChannel.Email, "Service disconnection warning", "Service may be disconnected if bill {reference} remains unpaid."),
            (MessageTypes.ServiceDisconnected, NotificationChannel.Email, "Service disconnected", "Service {reference} has been disconnected."),
            (MessageTypes.ServiceIssueReported, NotificationChannel.Push, "Service issue", "Sri Tel reported issue {reference}."),
            (MessageTypes.BillPaymentApplied, NotificationChannel.Email, "Bill balance updated", "Your payment was applied to bill {reference}. Open Sri-Care to view its balance.")
        };
        return entries.Select((row, i) => new NotificationTemplate
        {
            Id = Guid.Parse($"80000000-0000-4000-8000-{i + 1:D12}"), Name = row.Subject, NotificationType = row.Type,
            Channel = row.Channel, SubjectTemplate = row.Subject, ContentTemplate = row.Body
        }).ToArray();
    }
}

