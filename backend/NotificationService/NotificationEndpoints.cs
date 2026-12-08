using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SriCare.Contracts;
using SriCare.Hosting;

namespace SriCare.NotificationService;

public sealed record NotificationView(Guid Id, string Type, NotificationChannel Channel, string Subject, string Content,
    NotificationStatus Status, bool IsRead, DateTimeOffset CreatedAt, DateTimeOffset? SentAt);

public static class NotificationEndpoints
{
    public static void MapNotifications(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1/notifications").RequireAuthorization(p => p.RequireRole("Customer"));
        api.MapGet("", async (ClaimsPrincipal user, int? offset, int? limit, string? type, NotificationDbContext db, CancellationToken ct) =>
        {
            var owner = user.CustomerId();
            var page = ServiceHosting.Pagination(offset, limit);
            var rows = await db.Notifications.AsNoTracking().Where(x => x.CustomerId == owner && !x.IsSensitive &&
                    (type == null || x.NotificationType.StartsWith(type)))
                .OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Skip(page.Offset).Take(page.Limit).ToListAsync(ct);
            return new Page<NotificationView>(rows.Select(View).ToArray(), page.Offset, page.Limit);
        });
        api.MapGet("/unread-count", async (ClaimsPrincipal user, NotificationDbContext db, CancellationToken ct) =>
        {
            var owner = user.CustomerId();
            return new { count = await db.Notifications.CountAsync(x => x.CustomerId == owner && !x.IsSensitive && !x.IsRead, ct) };
        });
        api.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal user, NotificationDbContext db, CancellationToken ct) =>
            View(await FindAsync(db, user.CustomerId(), id, ct)));
        api.MapPatch("/{id:guid}/read", async (Guid id, ClaimsPrincipal user, NotificationDbContext db, CancellationToken ct) =>
        {
            var owner = user.CustomerId();
            var updated = await db.Notifications.Where(x => x.Id == id && x.CustomerId == owner && !x.IsSensitive)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.IsRead, true), ct);
            if (updated == 0) throw ApiException.Missing();
            return Results.NoContent();
        });
        if (app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("Demo:IntegrationEndpoints"))
        {
            var demo = app.MapGroup("/internal/v1/development").RequireAuthorization(ServiceHosting.Internal);
            if (!Broker.Enabled(app.Configuration))
                demo.MapPost("/messages", async (MessageEnvelope message, NotificationHandler handler, CancellationToken ct) =>
                    new { queued = await handler.HandleAsync(message, ct) });
            demo.MapPost("/inbox/{id:guid}/take", (Guid id, SimulationSender sender, HttpContext http) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var secret = sender.Take(id);
                return secret is null ? Results.NotFound() : Results.Ok(new { secret });
            });
            demo.MapPost("/inbox/recovery/take", (VerifySubscriber input, SimulationSender sender, HttpContext http) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var secret = sender.TakeRecovery(input.MobileNumber);
                return secret is null ? Results.NotFound() : Results.Ok(new { secret });
            });
        }
    }

    private static async Task<Notification> FindAsync(NotificationDbContext db, Guid owner, Guid id, CancellationToken ct) =>
        await db.Notifications.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.CustomerId == owner && !x.IsSensitive, ct)
            ?? throw ApiException.Missing();

    private static NotificationView View(Notification row) => new(row.Id, row.NotificationType, row.Channel, row.Subject,
        row.Content, row.Status, row.IsRead, row.CreatedAt, row.SentAt);
}

