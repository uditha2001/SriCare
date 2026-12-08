using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SriCare.Contracts;
using SriCare.Hosting;

namespace SriCare.NotificationService;

public sealed class NotificationHandler(NotificationDbContext db, ICustomerServiceClient customers, TimeProvider clock)
{
    public async Task<bool> HandleAsync(MessageEnvelope message, CancellationToken ct)
    {
        if (message.MessageId == Guid.Empty || message.MessageVersion != 1 ||
            string.IsNullOrWhiteSpace(message.MessageType) || message.MessageType.Length > 100)
            throw ApiException.Invalid("Unsupported notification message.");
        if (await db.Processed.AnyAsync(x => x.MessageId == message.MessageId, ct)) return false;

        var template = await db.Templates.AsNoTracking().SingleOrDefaultAsync(x => x.IsActive && x.NotificationType == message.MessageType, ct)
            ?? throw ApiException.Invalid("A notification template is unavailable.");
        var now = clock.GetUtcNow();
        var sensitive = message.MessageType is MessageTypes.SendOtp or MessageTypes.SendPasswordResetNotification;
        Notification? notification;
        if (sensitive)
        {
            var command = message.Payload.Deserialize<AuthenticationNotice>() ?? throw ApiException.Invalid("Notification command is invalid.");
            if (command.CustomerId == Guid.Empty || command.Recipient is not { Length: 12 } ||
                !command.Recipient.StartsWith("+947", StringComparison.Ordinal) || !command.Recipient[4..].All(char.IsAsciiDigit) ||
                string.IsNullOrEmpty(command.ProtectedContent) || command.ProtectedContent.Length > 4096 ||
                command.ExpiresAt > now.AddMinutes(30))
                throw ApiException.Invalid("Notification command is invalid.");
            notification = command.ExpiresAt <= now ? null : New(command.CustomerId, command.Recipient, command.ProtectedContent);
            if (notification is not null) notification.ExpiresAt = command.ExpiresAt;
        }
        else
        {
            var data = message.MessageType == MessageTypes.PaymentCompleted
                ? FromPayment(message.Payload.Deserialize<PaymentCompleted>())
                : message.Payload.Deserialize<CustomerEvent>();
            if (data is null || data.CustomerId == Guid.Empty || string.IsNullOrWhiteSpace(data.Reference) || data.Reference.Length > 200)
                throw ApiException.Invalid("Notification event is invalid.");
            var contact = await customers.ContactAsync(data.CustomerId, ct);
            if (contact is null || contact.CustomerId != data.CustomerId) throw ApiException.Missing();
            var recipient = template.Channel switch
            {
                NotificationChannel.Email => contact.Email,
                NotificationChannel.Sms => contact.MobileNumber,
                // The simulator addresses push to a customer ID. A real provider resolves registered device tokens.
                _ => contact.CustomerId.ToString("D")
            };
            if (string.IsNullOrWhiteSpace(recipient)) throw ApiException.Invalid("A notification recipient is unavailable.");
            notification = New(data.CustomerId, recipient, template.ContentTemplate
                .Replace("{name}", contact.FirstName, StringComparison.Ordinal).Replace("{reference}", data.Reference, StringComparison.Ordinal));
        }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({message.MessageId.ToString("D")}, 0))", ct);
        if (await db.Processed.AnyAsync(x => x.MessageId == message.MessageId, ct)) return false;
        db.Processed.Add(new ProcessedMessage { MessageId = message.MessageId, MessageType = message.MessageType, ProcessedAt = now });
        if (notification is not null) db.Notifications.Add(notification);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return notification is not null;

        Notification New(Guid customer, string recipient, string content) => new()
        {
            Id = message.MessageId, CustomerId = customer, NotificationType = message.MessageType,
            Channel = template.Channel, Subject = template.SubjectTemplate, Content = content,
            Recipient = recipient, IsSensitive = sensitive, Priority = sensitive ? 100 : 0,
            CreatedAt = now, NextAttemptAt = now
        };

        static CustomerEvent? FromPayment(PaymentCompleted? payment) =>
            payment is null ? null : new CustomerEvent(payment.CustomerId, payment.BillId.ToString("D"));
    }
}

