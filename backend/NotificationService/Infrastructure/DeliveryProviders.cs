using System.Collections.Concurrent;

namespace SriCare.NotificationService;

public sealed record DeliveryMessage(Guid Id, string Type, NotificationChannel Channel, string Recipient, string Subject,
    string Content, string? AuthenticationSecret, DateTimeOffset? ExpiresAt);
public interface IEmailSender { Task SendAsync(DeliveryMessage message, CancellationToken ct); }
public interface ISmsSender { Task SendAsync(DeliveryMessage message, CancellationToken ct); }
public interface IPushNotificationSender { Task SendAsync(DeliveryMessage message, CancellationToken ct); }

public sealed class SimulationSender(IHostEnvironment environment, IConfiguration config, TimeProvider clock)
    : IEmailSender, ISmsSender, IPushNotificationSender
{
    private readonly ConcurrentDictionary<Guid, (string Secret, DateTimeOffset ExpiresAt, string Type, string Recipient)> inbox = new();

    public Task SendAsync(DeliveryMessage message, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (environment.IsDevelopment() && config["Delivery:FailRecipient"] == message.Recipient)
            throw new InvalidOperationException("Simulated notification delivery failure.");
        if (environment.IsDevelopment() && config.GetValue<bool>("Demo:IntegrationEndpoints") &&
            message.AuthenticationSecret is string secret && message.ExpiresAt is DateTimeOffset expires && expires > clock.GetUtcNow())
            inbox.TryAdd(message.Id, (secret, expires, message.Type, message.Recipient));
        return Task.CompletedTask;
    }

    public string? Take(Guid id) => inbox.TryRemove(id, out var entry) && entry.ExpiresAt > clock.GetUtcNow()
        ? entry.Secret : null;

    public string? TakeRecovery(string recipient)
    {
        var now = clock.GetUtcNow();
        var latest = inbox.Where(entry => entry.Value.Type == SriCare.Contracts.MessageTypes.SendPasswordResetNotification &&
                entry.Value.Recipient == recipient && entry.Value.ExpiresAt > now)
            .OrderByDescending(entry => entry.Value.ExpiresAt).FirstOrDefault();
        return latest.Key == Guid.Empty ? null : Take(latest.Key);
    }

    public void PurgeExpired()
    {
        foreach (var (id, entry) in inbox)
            if (entry.ExpiresAt <= clock.GetUtcNow()) inbox.TryRemove(id, out _);
    }
}

