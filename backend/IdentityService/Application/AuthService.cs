using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SriCare.Contracts;
using SriCare.Hosting;

namespace SriCare.IdentityService;

public sealed class AuthOptions
{
    public static readonly TimeSpan PasswordResetLifetime = TimeSpan.FromMinutes(15);
    public int OtpMinutes { get; set; } = 5;
    public int OtpAttempts { get; set; } = 5;
    public int ResendSeconds { get; set; } = 60;
    public int AccessMinutes { get; set; } = 10;
    public int RefreshDays { get; set; } = 14;
}

public sealed record RequestOtp(string MobileNumber);
public sealed record VerifyOtp(Guid ChallengeId, string Code);
public sealed record FinishRegistration(string RegistrationToken, string Password);
public sealed record Login(string UserName, string Password);
public sealed record Refresh(string RefreshToken);
public sealed record ResetPassword(string UserName, string ResetToken, string NewPassword);
public sealed record ChangePassword(string CurrentPassword, string NewPassword);
public sealed record TokenPair(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt);

public sealed class AuthService(IdentityDbContext db, UserManager<ApplicationUser> users,
    ICustomerServiceClient customers, NoticeProtection notice,
    IDataProtectionProvider protection, JwtSettings jwt, IConfiguration config,
    IOptions<AuthOptions> options, TimeProvider clock)
{
    private readonly ITimeLimitedDataProtector tickets = protection.CreateProtector("SriCare.Register.v1").ToTimeLimitedDataProtector();
    private AuthOptions Settings => options.Value;
    private DateTimeOffset Now => clock.GetUtcNow();

    public async Task<Guid> RequestOtpAsync(RequestOtp request, string correlation, CancellationToken ct)
    {
        var challengeId = Guid.NewGuid();
        if (string.IsNullOrWhiteSpace(request.MobileNumber) || request.MobileNumber.Length > 32) return challengeId;
        var subscriber = await customers.VerifyAsync(request.MobileNumber, ct);
        if (subscriber is not { Eligible: true }) return challengeId;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({subscriber.CustomerId.ToString()}, 0))", ct);
        if (await db.Users.AnyAsync(x => x.CustomerId == subscriber.CustomerId, ct)) return challengeId;
        var now = Now;
        var last = await db.Otps.Where(x => x.CustomerId == subscriber.CustomerId)
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        if (last is not null && last.CreatedAt.AddSeconds(Math.Clamp(Settings.ResendSeconds, 10, 600)) > now)
            return challengeId;

        if (last is { VerifiedAt: null })
        {
            last.ConsumedAt = now;
            last.Version = Guid.NewGuid();
        }
        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        var expires = now.AddMinutes(Math.Clamp(Settings.OtpMinutes, 1, 15));
        db.Otps.Add(new OtpVerification
        {
            Id = challengeId, CustomerId = subscriber.CustomerId, MobileNumber = subscriber.MobileNumber,
            ProtectedCode = OtpHash(challengeId, code), CreatedAt = now, ExpiresAt = expires
        });
        db.Outbox.Add(OutboxMessage.From(MessageEnvelope.Create(MessageTypes.SendOtp, correlation,
            new AuthenticationNotice(subscriber.CustomerId, subscriber.MobileNumber, notice.Protect(code), expires))
            with { MessageId = challengeId }, expires));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return challengeId;
    }

    public async Task<string> VerifyOtpAsync(VerifyOtp request, CancellationToken ct)
    {
        var row = await db.Otps.FindAsync([request.ChallengeId], ct);
        var now = Now;
        if (row is null || row.ConsumedAt != null || row.VerifiedAt != null || row.ExpiresAt <= now ||
            row.AttemptCount >= Math.Clamp(Settings.OtpAttempts, 1, 10))
            throw ApiException.Invalid("The verification code is invalid or expired.");

        var valid = request.Code is { Length: 6 } && request.Code.All(char.IsAsciiDigit) &&
            ServiceHosting.SecretEquals(row.ProtectedCode, OtpHash(row.Id, request.Code));
        row.Version = Guid.NewGuid();
        if (valid)
        {
            row.VerifiedAt = now;
            row.ProtectedCode = "";
        }
        else row.AttemptCount++;
        await db.SaveChangesAsync(ct);
        if (!valid) throw ApiException.Invalid("The verification code is invalid or expired.");
        return tickets.Protect(row.Id.ToString("D"), TimeSpan.FromMinutes(10));
    }

    public async Task CompleteAsync(FinishRegistration request, string correlation, CancellationToken ct)
    {
        ValidatePasswordInput(request.Password);
        if (string.IsNullOrWhiteSpace(request.RegistrationToken) || request.RegistrationToken.Length > 2048)
            throw ApiException.Invalid("Registration authorization is invalid.");
        Guid id;
        try { id = Guid.Parse(tickets.Unprotect(request.RegistrationToken)); }
        catch (CryptographicException) { throw ApiException.Invalid("Registration authorization is invalid or expired."); }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var customer = await db.Otps.Where(x => x.Id == id).Select(x => (Guid?)x.CustomerId).SingleOrDefaultAsync(ct);
        if (customer is null) throw ApiException.Invalid("Registration authorization is invalid or expired.");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({customer.Value.ToString()}, 0))", ct);
        var row = await db.Otps.FindAsync([id], ct);
        if (row is null || row.VerifiedAt is null || row.ConsumedAt != null)
            throw ApiException.Invalid("Registration authorization is invalid or expired.");
        if (await db.Users.AnyAsync(x => x.CustomerId == row.CustomerId, ct))
            throw ApiException.Conflict("Registration could not be completed.");
        var subscriber = await customers.VerifyAsync(row.MobileNumber, ct);
        if (subscriber is not { Eligible: true } || subscriber.CustomerId != row.CustomerId)
            throw ApiException.Invalid("Registration could not be completed.");

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(), CustomerId = row.CustomerId, UserName = row.MobileNumber,
            PhoneNumber = row.MobileNumber, PhoneNumberConfirmed = true, LockoutEnabled = true
        };
        Check(await users.CreateAsync(user, request.Password));
        Check(await users.AddToRoleAsync(user, "Customer"));
        row.ConsumedAt = Now;
        row.Version = Guid.NewGuid();
        db.Outbox.Add(OutboxMessage.From(MessageEnvelope.Create(MessageTypes.CustomerRegistered, correlation,
            new CustomerEvent(row.CustomerId, row.CustomerId.ToString("D")))));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<TokenPair> LoginAsync(Login request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.UserName) || request.UserName.Length > 254 ||
            string.IsNullOrEmpty(request.Password) || request.Password.Length > 256)
            throw InvalidCredentials();
        var normalizedName = users.NormalizeName(request.UserName.Trim());
        var userId = await db.Users.Where(x => x.NormalizedUserName == normalizedName)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        if (userId is null)
        {
            // Keep an Identity password hash operation on the unknown-account path.
            users.PasswordHasher.VerifyHashedPassword(UnknownUser.User, UnknownUser.Hash, request.Password);
            throw InvalidCredentials();
        }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockUserAsync(userId.Value, ct);
        var user = await users.FindByIdAsync(userId.Value.ToString());
        if (user is not { IsActive: true } || await users.IsLockedOutAsync(user)) throw InvalidCredentials();
        if (!await users.CheckPasswordAsync(user, request.Password))
        {
            Check(await users.AccessFailedAsync(user));
            await transaction.CommitAsync(ct);
            throw InvalidCredentials();
        }
        Check(await users.ResetAccessFailedCountAsync(user));
        var pair = await IssueAsync(user, ct);
        await transaction.CommitAsync(ct);
        return pair;
    }

    public async Task<TokenPair> RotateAsync(string token, CancellationToken ct)
    {
        if (token is not { Length: 43 }) throw InvalidCredentials();
        var hash = Hash(token);
        var userId = await db.RefreshTokens.Where(x => x.TokenHash == hash)
            .Select(x => (Guid?)x.UserId).SingleOrDefaultAsync(ct);
        if (userId is null) throw InvalidCredentials();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockUserAsync(userId.Value, ct);
        var current = await FindRefreshAsync(token, ct);
        var user = current is null ? null : await users.FindByIdAsync(current.UserId.ToString());
        if (current is null || user is not { IsActive: true } || await users.IsLockedOutAsync(user))
            throw InvalidCredentials();
        current.RevokedAt = Now;
        try
        {
            var pair = await IssueAsync(user, ct);
            await transaction.CommitAsync(ct);
            return pair;
        }
        catch (DbUpdateConcurrencyException) { throw InvalidCredentials(); }
    }

    public async Task LogoutAsync(string token, CancellationToken ct)
    {
        var row = await FindRefreshAsync(token, ct);
        if (row is null) return;
        row.RevokedAt = Now;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { }
    }

    public async Task ForgotAsync(RequestOtp request, string correlation, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.MobileNumber) || request.MobileNumber.Length > 32) return;
        var subscriber = await customers.VerifyAsync(request.MobileNumber, ct);
        if (subscriber is not { Eligible: true }) return;
        var user = await users.FindByNameAsync(subscriber.MobileNumber);
        if (user is not { IsActive: true, PhoneNumberConfirmed: true } || user.CustomerId != subscriber.CustomerId ||
            user.PhoneNumber != subscriber.MobileNumber) return;
        var token = await users.GeneratePasswordResetTokenAsync(user);
        var expires = Now.Add(AuthOptions.PasswordResetLifetime);
        db.Outbox.Add(OutboxMessage.From(MessageEnvelope.Create(MessageTypes.SendPasswordResetNotification, correlation,
            new AuthenticationNotice(subscriber.CustomerId, subscriber.MobileNumber, notice.Protect(token), expires)), expires));
        await db.SaveChangesAsync(ct);
    }

    public async Task ResetAsync(ResetPassword request, CancellationToken ct)
    {
        ValidatePasswordInput(request.NewPassword);
        if (string.IsNullOrWhiteSpace(request.UserName) || request.UserName.Length > 254 ||
            string.IsNullOrWhiteSpace(request.ResetToken) || request.ResetToken.Length > 2048)
            throw ApiException.Invalid("Password reset request is invalid.");
        var normalizedName = users.NormalizeName(request.UserName);
        var userId = await db.Users.Where(x => x.NormalizedUserName == normalizedName)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        if (userId is null) throw ApiException.Invalid("Password reset request is invalid.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockUserAsync(userId.Value, ct);
        var user = await users.FindByIdAsync(userId.Value.ToString());
        if (user is not { IsActive: true }) throw ApiException.Invalid("Password reset request is invalid.");
        var result = await users.ResetPasswordAsync(user, request.ResetToken, request.NewPassword);
        if (!result.Succeeded && result.Errors.Any(e => e.Code == "InvalidToken"))
            throw ApiException.Invalid("Password reset request is invalid.");
        Check(result);
        await RevokeAsync(user.Id, ct);
        await transaction.CommitAsync(ct);
    }

    public async Task ChangeAsync(ClaimsPrincipal principal, ChangePassword request, CancellationToken ct)
    {
        ValidatePasswordInput(request.CurrentPassword);
        ValidatePasswordInput(request.NewPassword);
        if (!Guid.TryParse(principal.FindFirstValue("sub"), out var userId)) throw InvalidCredentials();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockUserAsync(userId, ct);
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is not { IsActive: true }) throw InvalidCredentials();
        Check(await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword));
        await RevokeAsync(user.Id, ct);
        await transaction.CommitAsync(ct);
    }

    private async Task RevokeAsync(Guid user, CancellationToken ct)
    {
        var now = Now;
        await db.RefreshTokens.Where(x => x.UserId == user && x.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.RevokedAt, now), ct);
    }

    // Password updates and refresh issuance must commit in order for revocation to cover a concurrent rotation.
    private Task LockUserAsync(Guid userId, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({$"user:{userId:D}"}, 0))", ct);

    private Task<RefreshToken?> FindRefreshAsync(string token, CancellationToken ct)
    {
        if (token is not { Length: 43 }) return Task.FromResult<RefreshToken?>(null);
        var hash = Hash(token);
        var now = Now;
        return db.RefreshTokens.SingleOrDefaultAsync(x => x.TokenHash == hash && x.RevokedAt == null && x.ExpiresAt > now, ct);
    }

    private async Task<TokenPair> IssueAsync(ApplicationUser user, CancellationToken ct)
    {
        var now = Now;
        var expiration = now.AddMinutes(Math.Clamp(Settings.AccessMinutes, 1, 30));
        var claims = new List<Claim> { new("sub", user.Id.ToString()), new("jti", Guid.NewGuid().ToString()) };
        if (user.CustomerId is Guid id) claims.Add(new("customer_id", id.ToString()));
        claims.AddRange((await users.GetRolesAsync(user)).Select(role => new Claim("role", role)));
        var jwtToken = new JwtSecurityToken(jwt.Issuer, jwt.Audience, claims, now.UtcDateTime,
            expiration.UtcDateTime, new SigningCredentials(jwt.SigningKey, SecurityAlgorithms.HmacSha256));
        var refresh = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(), UserId = user.Id, TokenHash = Hash(refresh), CreatedAt = now,
            ExpiresAt = now.AddDays(Math.Clamp(Settings.RefreshDays, 1, 60))
        });
        await db.SaveChangesAsync(ct);
        return new(new JwtSecurityTokenHandler().WriteToken(jwtToken), refresh, expiration);
    }

    private string OtpHash(Guid id, string code)
    {
        var secret = config["Security:OtpKey"];
        if (secret is null || Encoding.UTF8.GetByteCount(secret) < 32)
            throw new InvalidOperationException("Configure Security:OtpKey with at least 32 bytes.");
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{id:D}:{code}")));
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static ApiException InvalidCredentials() => new(401, "Credentials are invalid.");
    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded) throw ApiException.Invalid(string.Join(" ", result.Errors.Select(e => e.Code)));
    }

    private static void ValidatePasswordInput(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length > 256) throw ApiException.Invalid("Supply a valid password.");
    }

    private static class UnknownUser
    {
        internal static readonly ApplicationUser User = new();
        internal static readonly string Hash = new PasswordHasher<ApplicationUser>().HashPassword(User, "Unknown-account1!");
    }
}

