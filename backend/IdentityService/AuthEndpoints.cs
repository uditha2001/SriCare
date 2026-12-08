using System.Security.Claims;

namespace SriCare.IdentityService;

public static class AuthEndpoints
{
    private const string BrowserHeader = "X-SriCare-Browser";
    private const string RefreshCookie = "sricare.refresh";

    public static void MapAuthentication(this WebApplication app)
    {
        var auth = app.MapGroup("/api/v1/auth").RequireRateLimiting("auth");
        auth.MapPost("/register/request-otp", async (RequestOtp request, AuthService service, HttpContext http, CancellationToken ct) =>
            Results.Accepted(value: new { challengeId = await service.RequestOtpAsync(request, http.TraceIdentifier, ct) }));
        auth.MapPost("/register/verify-otp", async (VerifyOtp request, AuthService service, CancellationToken ct) =>
            new { registrationToken = await service.VerifyOtpAsync(request, ct) });
        auth.MapPost("/register/complete", async (FinishRegistration request, AuthService service, HttpContext http, CancellationToken ct) =>
        {
            await service.CompleteAsync(request, http.TraceIdentifier, ct);
            return Results.NoContent();
        });
        auth.MapPost("/login", async (Login request, AuthService service, HttpContext http, CancellationToken ct) =>
            TokenResponse(await service.LoginAsync(request, ct), http));
        auth.MapPost("/refresh", async (Refresh request, AuthService service, HttpContext http, CancellationToken ct) =>
            TokenResponse(await service.RotateAsync(RefreshValue(request, http), ct), http));
        auth.MapPost("/logout", async (Refresh request, AuthService service, HttpContext http, CancellationToken ct) =>
        {
            await service.LogoutAsync(RefreshValue(request, http), ct);
            if (Browser(http)) http.Response.Cookies.Delete(RefreshCookie, CookieSettings(http));
            return Results.NoContent();
        });
        auth.MapPost("/forgot-password", async (RequestOtp request, AuthService service, HttpContext http, CancellationToken ct) =>
        {
            await service.ForgotAsync(request, http.TraceIdentifier, ct);
            return Results.Accepted();
        });
        auth.MapPost("/reset-password", async (ResetPassword request, AuthService service, CancellationToken ct) =>
        {
            await service.ResetAsync(request, ct);
            return Results.NoContent();
        });
        auth.MapPost("/change-password", async (ChangePassword request, ClaimsPrincipal user, AuthService service, CancellationToken ct) =>
        {
            await service.ChangeAsync(user, request, ct);
            return Results.NoContent();
        }).RequireAuthorization();
    }

    private static bool Browser(HttpContext http) => http.Request.Headers[BrowserHeader] == "1";

    private static string RefreshValue(Refresh request, HttpContext http) =>
        Browser(http) ? http.Request.Cookies[RefreshCookie] ?? "" : request.RefreshToken;

    private static CookieOptions CookieSettings(HttpContext http) => new()
    {
        HttpOnly = true, Secure = http.Request.IsHttps || !http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment(),
        SameSite = SameSiteMode.Strict, Path = "/api/v1/auth", IsEssential = true
    };

    private static IResult TokenResponse(TokenPair pair, HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!Browser(http)) return Results.Ok(pair);
        http.Response.Cookies.Append(RefreshCookie, pair.RefreshToken, CookieSettings(http));
        return Results.Ok(new { pair.AccessToken, pair.ExpiresAt });
    }
}

