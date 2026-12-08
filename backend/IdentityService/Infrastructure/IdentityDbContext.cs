using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SriCare.Hosting;

namespace SriCare.IdentityService;

public sealed class ApplicationUser : IdentityUser<Guid>
{
    public Guid? CustomerId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class RefreshToken
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class OtpVerification
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public string MobileNumber { get; set; } = "";
    public string Purpose { get; set; } = "Registration";
    public string ProtectedCode { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
}

public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options)
    : Microsoft.AspNetCore.Identity.EntityFrameworkCore.IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<OtpVerification> Otps => Set<OtpVerification>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<IdentityRole<Guid>>().HasData(
            Role("90000000-0000-4000-8000-000000000001", "Customer"),
            Role("90000000-0000-4000-8000-000000000002", "Administrator"),
            Role("90000000-0000-4000-8000-000000000003", "SupportAgent"));
        model.Entity<ApplicationUser>().HasIndex(x => x.CustomerId).IsUnique();
        model.Entity<RefreshToken>(entity =>
        {
            entity.Property(x => x.TokenHash).HasMaxLength(64);
            entity.Property(x => x.RevokedAt).IsConcurrencyToken();
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<OtpVerification>(entity =>
        {
            entity.Property(x => x.MobileNumber).HasMaxLength(12);
            entity.Property(x => x.ProtectedCode).HasMaxLength(64);
            entity.Property(x => x.Purpose).HasMaxLength(30);
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => new { x.CustomerId, x.CreatedAt });
        });
        OutboxMessage.Configure(model.Entity<OutboxMessage>());
    }

    private static IdentityRole<Guid> Role(string id, string name) =>
        new() { Id = Guid.Parse(id), Name = name, NormalizedName = name.ToUpperInvariant(), ConcurrencyStamp = id };
}

public static class IdentitySeed
{
    public static async Task SeedAsync(IServiceProvider services, CancellationToken ct)
    {
        var password = services.GetRequiredService<IConfiguration>()["Demo:AdminPassword"];
        if (string.IsNullOrEmpty(password)) return;
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var admin = await users.FindByNameAsync("demo.admin");
        if (admin is null)
        {
            admin = new ApplicationUser { Id = Guid.NewGuid(), UserName = "demo.admin", LockoutEnabled = true };
            Check(await users.CreateAsync(admin, password));
        }
        if (!await users.IsInRoleAsync(admin, "Administrator")) Check(await users.AddToRoleAsync(admin, "Administrator"));
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded) throw new InvalidOperationException("Demonstration identity setup failed.");
    }
}

public sealed class AuthenticationRetention(IServiceScopeFactory scopes, ILogger<AuthenticationRetention> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
                var now = DateTimeOffset.UtcNow;
                await db.Outbox.Where(x => x.ExpiresAt <= now && x.DiscardedAt == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.Payload, "{}").SetProperty(x => x.DiscardedAt, now), ct);
                await db.Otps.Where(x => x.ExpiresAt < now.AddMinutes(-30)).ExecuteDeleteAsync(ct);
                await db.RefreshTokens.Where(x => x.ExpiresAt < now.AddDays(-1)).ExecuteDeleteAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Authentication retention failed with {ErrorType}", ex.GetType().Name);
            }
        }
    }
}

