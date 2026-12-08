using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using SriCare.Contracts;

namespace SriCare.Hosting;

public static class Broker
{
    public const string Commands = "sricare.commands";
    public const string Events = "sricare.events";
    private const int Attempts = 8;

    public static readonly IReadOnlyDictionary<string, (string Exchange, string Key)> Routes =
        new Dictionary<string, (string, string)>
        {
            [MessageTypes.SendOtp] = (Commands, "identity.otp.requested"),
            [MessageTypes.SendPasswordResetNotification] = (Commands, "identity.password-reset.requested"),
            [MessageTypes.CustomerRegistered] = (Events, "customer.registered"),
            [MessageTypes.BillGenerated] = (Events, "billing.bill.generated"),
            [MessageTypes.BillPaymentReminder] = (Events, "billing.bill.reminder"),
            [MessageTypes.BillOverdue] = (Events, "billing.bill.overdue"),
            [MessageTypes.BillPaymentApplied] = (Events, "billing.payment.applied"),
            [MessageTypes.PaymentCompleted] = (Events, "payment.completed"),
            [MessageTypes.PaymentFailed] = (Events, "payment.failed"),
            [MessageTypes.SubscriptionActivated] = (Events, "subscription.activated"),
            [MessageTypes.SubscriptionDeactivated] = (Events, "subscription.deactivated"),
            [MessageTypes.SubscriptionActivationFailed] = (Events, "subscription.activation.failed"),
            [MessageTypes.ServiceDisconnectionWarning] = (Events, "service.disconnection.warning"),
            [MessageTypes.ServiceDisconnected] = (Events, "service.disconnected"),
            [MessageTypes.ServiceIssueReported] = (Events, "service.issue.reported")
        };

    private static readonly string[] Queues =
    [
        "sricare.core.payment-events",
        "sricare.notification.authentication",
        "sricare.notification.registration",
        "sricare.notification.billing",
        "sricare.notification.payment",
        "sricare.notification.subscription",
        "sricare.notification.service-alerts"
    ];

    public static void AddOutbox<T>(this WebApplicationBuilder builder) where T : DbContext
    {
        if (Enabled(builder.Configuration)) builder.Services.AddHostedService<OutboxWorker<T>>();
    }

    public static bool Enabled(IConfiguration config) => !string.IsNullOrWhiteSpace(config["Broker:Uri"]);

    public static void AddBrokerConsumer<T>(this WebApplicationBuilder builder, string queuePrefix,
        Func<T, MessageEnvelope, CancellationToken, Task> handle) where T : notnull
    {
        if (!Enabled(builder.Configuration)) return;
        builder.Services.AddHostedService(services => new ConsumerWorker(
            services.GetRequiredService<IConfiguration>(), services.GetRequiredService<IServiceScopeFactory>(),
            services.GetRequiredService<ILogger<ConsumerWorker>>(),
            Queues.Where(queue => queue.StartsWith(queuePrefix, StringComparison.Ordinal)).ToArray(),
            (services, message, ct) => handle(services.GetRequiredService<T>(), message, ct)));
    }

    private static Task<IConnection> ConnectAsync(IConfiguration config, CancellationToken ct) =>
        new ConnectionFactory
        {
            Uri = new Uri(config["Broker:Uri"]!),
            AutomaticRecoveryEnabled = false,
            RequestedConnectionTimeout = TimeSpan.FromSeconds(5)
        }.CreateConnectionAsync(ct);

    private sealed class OutboxWorker<T>(IConfiguration config, IServiceScopeFactory scopes,
        ILogger<OutboxWorker<T>> logger) : BackgroundService where T : DbContext
    {
        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            var delay = 1;
            var nextCleanup = DateTimeOffset.MinValue;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var connection = await ConnectAsync(config, ct);
                    await using var channel = await connection.CreateChannelAsync(new CreateChannelOptions(true, true), ct);
                    while (channel.IsOpen && !ct.IsCancellationRequested)
                    {
                        var now = DateTimeOffset.UtcNow;
                        if (now >= nextCleanup)
                        {
                            await CleanOutboxAsync(now, ct);
                            nextCleanup = now.AddHours(1);
                        }
                        var workFound = await PublishNextAsync(channel, ct);
                        delay = 1;
                        if (!workFound) await Task.Delay(500, ct);
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logger.LogWarning("Outbox will retry after {DelaySeconds}s ({FailureType})", delay, ex.GetType().Name);
                    await Task.Delay(TimeSpan.FromSeconds(delay), ct);
                    delay = Math.Min(30, delay * 2);
                }
            }
        }

        private async Task CleanOutboxAsync(DateTimeOffset now, CancellationToken ct)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<T>();
            var records = db.Set<OutboxMessage>();
            var cutoff = now.AddDays(-30);
            await records.Where(row => row.ProcessedAt < cutoff || row.DiscardedAt < cutoff)
                .ExecuteDeleteAsync(ct);
        }

        private async Task<bool> PublishNextAsync(IChannel channel, CancellationToken ct)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<T>();
            var schema = db.Model.FindEntityType(typeof(OutboxMessage))?.GetSchema();
            var sql = schema == "integration"
                ? """SELECT * FROM integration.outbox_messages WHERE "ProcessedAt" IS NULL AND "DiscardedAt" IS NULL AND "RetryCount" < 8 ORDER BY "CreatedAt", "Id" LIMIT 1 FOR UPDATE SKIP LOCKED"""
                : """SELECT * FROM public.outbox_messages WHERE "ProcessedAt" IS NULL AND "DiscardedAt" IS NULL AND "RetryCount" < 8 ORDER BY "CreatedAt", "Id" LIMIT 1 FOR UPDATE SKIP LOCKED""";
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var pending = await db.Set<OutboxMessage>().FromSqlRaw(sql).ToListAsync(ct);
            if (pending.Count == 0) return false;
            var row = pending[0];
            if (row.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                row.Payload = "{}";
                row.DiscardedAt = DateTimeOffset.UtcNow;
            }
            else if (!Routes.TryGetValue(row.MessageType, out var route))
            {
                row.RetryCount = Attempts;
                logger.LogError("Outbox message {MessageId} has no configured route", row.Id);
            }
            else
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var properties = new BasicProperties
                {
                    MessageId = row.Id.ToString("D"),
                    Type = row.MessageType,
                    ContentType = "application/json",
                    Persistent = true
                };
                if (row.ExpiresAt is DateTimeOffset expires)
                    properties.Expiration = Math.Max(1, (long)(expires - DateTimeOffset.UtcNow).TotalMilliseconds)
                        .ToString(CultureInfo.InvariantCulture);
                try
                {
                    await channel.BasicPublishAsync(route.Exchange, route.Key, true, properties,
                        Encoding.UTF8.GetBytes(row.Payload), timeout.Token);
                    row.ProcessedAt = DateTimeOffset.UtcNow;
                    if (row.ExpiresAt is not null) row.Payload = "{}";
                }
                catch (PublishException)
                {
                    row.RetryCount++;
                    logger.LogWarning("Broker did not accept message {MessageId}, attempt {Attempt}", row.Id, row.RetryCount);
                }
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            if (row.ProcessedAt is null && row.DiscardedAt is null)
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(20, row.RetryCount * 2)), ct);
            return true;
        }
    }

    private sealed class ConsumerWorker(IConfiguration config, IServiceScopeFactory scopes, ILogger<ConsumerWorker> logger,
        string[] queues, Func<IServiceProvider, MessageEnvelope, CancellationToken, Task> handle) : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken ct) =>
            Task.WhenAll(queues.Select(queue => ConsumeAsync(queue, ct)));

        private async Task ConsumeAsync(string queue, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var connection = await ConnectAsync(config, ct);
                    await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
                    var prefetch = (ushort)Math.Clamp(config.GetValue("Broker:Prefetch", 4), 1, 32);
                    await channel.BasicQosAsync(0, prefetch, false, ct);
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    channel.ChannelShutdownAsync += (_, _) => { closed.TrySetResult(); return Task.CompletedTask; };
                    var consumer = new AsyncEventingBasicConsumer(channel);
                    consumer.ReceivedAsync += async (_, delivery) =>
                    {
                        try
                        {
                            var message = JsonSerializer.Deserialize<MessageEnvelope>(delivery.Body.Span) ?? throw new JsonException();
                            if (!Routes.TryGetValue(message.MessageType, out var route) || route.Key != delivery.RoutingKey ||
                                route.Exchange != delivery.Exchange) throw new JsonException();
                            using var context = logger.BeginScope(new Dictionary<string, object>
                            {
                                ["MessageId"] = message.MessageId,
                                ["CorrelationId"] = message.CorrelationId
                            });
                            await using var scope = scopes.CreateAsyncScope();
                            await handle(scope.ServiceProvider, message, ct);
                            await channel.BasicAckAsync(delivery.DeliveryTag, false, ct);
                        }
                        catch (Exception ex) when (!ct.IsCancellationRequested)
                        {
                            var retry = ex is not (JsonException or ApiException { Status: >= 400 and < 500 });
                            logger.LogWarning("Consumer {Queue} processing failed ({FailureType}), retry={Retry}",
                                queue, ex.GetType().Name, retry);
                            if (retry)
                            {
                                object? count = null;
                                delivery.BasicProperties.Headers?.TryGetValue("x-delivery-count", out count);
                                await Task.Delay(TimeSpan.FromSeconds(count is long n ? Math.Clamp(n + 1, 1, 8) : 1), ct);
                            }
                            if (channel.IsOpen) await channel.BasicNackAsync(delivery.DeliveryTag, false, retry, ct);
                        }
                    };
                    await channel.BasicConsumeAsync(queue, false, consumer, ct);
                    await closed.Task.WaitAsync(ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logger.LogWarning("Broker consumer {Queue} will reconnect ({FailureType})", queue, ex.GetType().Name);
                }
                if (!ct.IsCancellationRequested) await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }
    }
}
