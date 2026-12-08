using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SriCare.Hosting;

namespace SriCare.NotificationService;

public sealed class DeliveryOptions
{
    public int Concurrency { get; set; } = 2;
    public int PollSeconds { get; set; } = 2;
    public int RetrySeconds { get; set; } = 15;
    public int MaxAttempts { get; set; } = 3;
    public int LeaseSeconds { get; set; } = 60;
}

public sealed class DeliveryProcessor(NotificationDbContext db, IEmailSender email, ISmsSender sms,
    IPushNotificationSender push, NoticeProtection protection, TimeProvider clock, IOptions<DeliveryOptions> options,
    ILogger<DeliveryProcessor> logger)
{
    private DeliveryOptions Settings => options.Value;
    private int Maximum => Math.Clamp(Settings.MaxAttempts, 1, 10);

    public async Task<bool> DeliverNextAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        Notification? row;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var rows = await db.Notifications.FromSqlInterpolated($"""
                SELECT * FROM notifications
                WHERE "Status" IN (0, 1) AND "NextAttemptAt" <= {now}
                ORDER BY "Priority" DESC, "CreatedAt", "Id"
                LIMIT 1 FOR UPDATE SKIP LOCKED
                """).ToListAsync(ct);
            row = rows.SingleOrDefault();
            if (row is null) return false;
            if (row.Status == NotificationStatus.Processing)
            {
                var abandoned = await db.Attempts.SingleAsync(x => x.NotificationId == row.Id && x.AttemptNumber == row.AttemptCount, ct);
                abandoned.Status = NotificationStatus.Failed;
                abandoned.FailureReason = "Delivery lease expired.";
            }
            if (row.ExpiresAt <= now || row.AttemptCount >= Maximum)
            {
                Finish(row, NotificationStatus.Failed);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return true;
            }
            row.AttemptCount++;
            row.LeaseId = Guid.NewGuid();
            row.Status = NotificationStatus.Processing;
            row.NextAttemptAt = now.AddSeconds(Math.Clamp(Settings.LeaseSeconds, 15, 300));
            db.Attempts.Add(new NotificationAttempt
            {
                NotificationId = row.Id, AttemptNumber = row.AttemptCount,
                Status = NotificationStatus.Processing, AttemptedAt = now
            });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        string? failure = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(Settings.LeaseSeconds, 15, 300) - 5));
            if (row.ExpiresAt <= clock.GetUtcNow()) throw new InvalidOperationException("Notification expired.");
            var secret = row.IsSensitive ? protection.Unprotect(row.Content) : null;
            var content = secret is null ? row.Content : await RenderAuthenticationAsync(row, secret, timeout.Token);
            var message = new DeliveryMessage(row.Id, row.NotificationType, row.Channel, row.Recipient, row.Subject, content, secret, row.ExpiresAt);
            await (row.Channel switch
            {
                NotificationChannel.Email => email.SendAsync(message, timeout.Token),
                NotificationChannel.Sms => sms.SendAsync(message, timeout.Token),
                _ => push.SendAsync(message, timeout.Token)
            });
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            failure = "Delivery provider failed or the payload expired.";
            logger.LogWarning("Notification {NotificationId} delivery attempt {Attempt} failed ({ErrorType})",
                row.Id, row.AttemptCount, ex.GetType().Name);
        }

        var attempt = await db.Attempts.SingleAsync(x => x.NotificationId == row.Id && x.AttemptNumber == row.AttemptCount, ct);
        attempt.Status = failure is null ? NotificationStatus.Sent : NotificationStatus.Failed;
        attempt.FailureReason = failure;
        if (failure is null)
        {
            row.SentAt = clock.GetUtcNow();
            Finish(row, NotificationStatus.Sent);
        }
        else if (row.AttemptCount >= Maximum || row.ExpiresAt <= clock.GetUtcNow())
            Finish(row, NotificationStatus.Failed);
        else
        {
            row.Status = NotificationStatus.Pending;
            row.LeaseId = null;
            row.NextAttemptAt = clock.GetUtcNow().AddSeconds(Math.Clamp(Settings.RetrySeconds, 1, 600) * row.AttemptCount);
        }

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { /* The lease has been reclaimed by another worker. */ }
        return true;
    }

    public Task PurgeExpiredAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.Notifications.Where(x => x.IsSensitive && x.ExpiresAt <= now && x.Content != "")
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Content, "").SetProperty(x => x.Recipient, ""), ct);
    }

    private async Task<string> RenderAuthenticationAsync(Notification row, string secret, CancellationToken ct)
    {
        var template = await db.Templates.AsNoTracking().SingleAsync(x => x.NotificationType == row.NotificationType &&
            x.Channel == row.Channel && x.IsActive, ct);
        return template.ContentTemplate.Replace("{secret}", secret, StringComparison.Ordinal);
    }

    private static void Finish(Notification row, NotificationStatus status)
    {
        row.Status = status;
        row.LeaseId = null;
        if (row.IsSensitive)
        {
            row.Content = "";
            row.Recipient = "";
        }
    }
}

public sealed class DeliveryWorker(IServiceScopeFactory scopes, IOptions<DeliveryOptions> options,
    SimulationSender simulation, ILogger<DeliveryWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken ct) =>
        Task.WhenAll(Enumerable.Range(0, Math.Clamp(options.Value.Concurrency, 1, 8))
            .Select(index => WorkAsync(index == 0, ct)));

    private async Task WorkAsync(bool cleanup, CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(options.Value.PollSeconds, 1, 60));
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<DeliveryProcessor>();
                if (cleanup)
                {
                    simulation.PurgeExpired();
                    await processor.PurgeExpiredAsync(ct);
                }
                if (await processor.DeliverNextAsync(ct)) continue;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Notification worker could not process its queue ({ErrorType})", ex.GetType().Name);
            }
            await Task.Delay(interval, ct);
        }
    }
}

