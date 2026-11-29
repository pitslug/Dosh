using System.Net;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Auth;

/// <summary>The <c>/api/auth</c> endpoints (docs/SPEC.md 4.1).</summary>
public static class AuthEndpoints
{
    /// <summary>The one message for every failed password sign-in, whatever the cause.</summary>
    public const string LoginFailedDetail = "That username and password did not match an account.";

    public sealed record SetupRequest(string? Username, string? DisplayName, string? Password);
    public sealed record LoginRequest(string? Username, string? Password);
    public sealed record ConfigResponse(string AppName, bool PasswordEnabled, bool OidcEnabled, string OidcLabel, bool NeedsSetup);
    public sealed record MeResponse(Guid Id, string Username, string DisplayName, bool IsAdmin);

    public static void Map(IEndpointRouteBuilder api)
    {
        // Each anonymous endpoint opts out individually: an AllowAnonymous on the group would also cover /me.
        var auth = api.MapGroup("/auth");
        auth.MapGet("/config", GetConfigAsync).AllowAnonymous();
        auth.MapPost("/setup", SetupAsync).AllowAnonymous();
        auth.MapPost("/login", LoginAsync).AllowAnonymous();
        auth.MapPost("/logout", (Delegate)LogoutAsync).AllowAnonymous(); // cast: otherwise it binds as a RequestDelegate and the result is dropped
        auth.MapGet("/me", MeAsync);
        auth.MapGet("/oidc/start", StartOidc).AllowAnonymous();
    }

    private static async Task<ConfigResponse> GetConfigAsync(IOptions<AuthSettings> options, FirstUserSetup firstUser, CancellationToken ct)
    {
        var s = options.Value;
        return new ConfigResponse(s.AppName, s.PasswordEnabled, s.OidcEnabled, s.OidcLabel, NeedsSetup: !await firstUser.IsCompleteAsync(ct));
    }

    private static async Task<IResult> SetupAsync(SetupRequest body, HttpContext http, IOptions<AuthSettings> options,
        FirstUserSetup firstUser, PasswordHasher hasher, PasswordHashingGate gate, CancellationToken ct)
    {
        if (!options.Value.PasswordEnabled)
            return Problem(StatusCodes.Status400BadRequest, "Password sign-in is turned off",
                "Password sign-in is turned off, so the first account is created by signing in with single sign-on.");

        var error = UsernameRules.ValidateUsername(body.Username) ?? UsernameRules.ValidateDisplayName(body.DisplayName) ?? UsernameRules.ValidatePassword(body.Password);
        if (error is not null) return Problem(StatusCodes.Status400BadRequest, "Check the details", error);

        if (await firstUser.IsCompleteAsync(ct)) return SetupAlreadyDone();

        var (ran, hash) = await gate.TryRunAsync(() => hasher.Hash(body.Password!), ct);
        if (!ran) return Busy();

        var user = new User { DisplayName = body.DisplayName!.Trim(), PasswordHash = hash };
        user.SetUsername(body.Username!);
        if (!await firstUser.TryCreateFirstAdminAsync(user, ct)) return SetupAlreadyDone();

        await SignInAsync(http, user);
        return Results.NoContent();
    }

    private static async Task<IResult> LoginAsync(LoginRequest body, HttpContext http, IOptions<AuthSettings> options,
        AppDbContext db, PasswordHasher hasher, PasswordHashingGate gate, LoginThrottle throttle, CancellationToken ct)
    {
        if (!options.Value.PasswordEnabled)
            return Problem(StatusCodes.Status400BadRequest, "Password sign-in is turned off", "Password sign-in is turned off. Use single sign-on.");

        // Reserve the attempt before touching the database or the hasher, so parallel requests cannot outrun the limit.
        var normalised = UsernameRules.Normalise(body.Username ?? "");
        var address = ClientAddress(http);
        if (!throttle.TryBeginAttempt(normalised, address))
            return Problem(StatusCodes.Status429TooManyRequests, "Too many attempts", "Too many sign-in attempts. Wait a few minutes and try again.");

        var password = body.Password ?? "";
        var (ran, user) = await gate.TryRunAsync(async () =>
        {
            var found = await db.Set<User>().SingleOrDefaultAsync(u => u.NormalisedUsername == normalised, ct);

            // Exactly one hash runs whether or not the user exists or has a password, so timing gives nothing away.
            var storedHash = found?.PasswordHash ?? hasher.DummyHash;
            var passwordMatches = password.Length <= UsernameRules.MaxPasswordLength && hasher.Verify(password, storedHash);
            if (found?.PasswordHash is null || found.IsDisabled || !passwordMatches) return null;

            if (hasher.NeedsRehash(found.PasswordHash)) found.PasswordHash = hasher.Hash(password);
            return found;
        }, ct);

        if (!ran)
        {
            throttle.CancelAttempt(normalised, address);
            return Busy();
        }
        if (user is null) return Problem(StatusCodes.Status401Unauthorized, "Sign-in failed", LoginFailedDetail); // the reservation stands as the failure

        throttle.RecordSuccess(normalised, address);
        await db.SaveChangesAsync(ct); // stores a re-hash, if one was made
        await SignInAsync(http, user);
        return Results.NoContent();
    }

    private static async Task<IResult> LogoutAsync(HttpContext http)
    {
        await http.SignOutAsync(AuthNames.CookieScheme);
        return Results.NoContent();
    }

    private static async Task<IResult> MeAsync(HttpContext http, AppDbContext db, CancellationToken ct)
    {
        var id = AuthPrincipal.UserId(http.User);
        var user = id is null ? null : await db.Set<User>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == id.Value, ct);
        return user is null ? Results.Unauthorized() : Results.Ok(new MeResponse(user.Id, user.Username, user.DisplayName, user.IsAdmin));
    }

    private static IResult StartOidc(string? returnUrl, IOptions<AuthSettings> options)
    {
        if (!options.Value.OidcEnabled)
            return Problem(StatusCodes.Status404NotFound, "Single sign-on is not set up", "Single sign-on is not set up on this server.");

        var properties = new AuthenticationProperties { RedirectUri = ReturnUrl.MakeSafe(returnUrl), IsPersistent = true };
        return Results.Challenge(properties, [AuthNames.OidcScheme]);
    }

    private static Task SignInAsync(HttpContext http, User user) =>
        http.SignInAsync(AuthNames.CookieScheme, AuthPrincipal.Create(user), new AuthenticationProperties { IsPersistent = true });

    /// <summary>The client address after trusted forwarded headers have been applied; IPv4-mapped IPv6 is folded to IPv4.</summary>
    private static string ClientAddress(HttpContext http)
    {
        var address = http.Connection.RemoteIpAddress;
        if (address is null) return "unknown";
        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }

    private static IResult SetupAlreadyDone() =>
        Problem(StatusCodes.Status409Conflict, "Already set up", "This server already has its first account. Sign in instead.");

    /// <summary>Every password-hashing slot stayed busy for the whole wait.</summary>
    internal static IResult Busy() =>
        Problem(StatusCodes.Status429TooManyRequests, "Server busy", "The server is busy. Try again in a moment.");

    internal static IResult Problem(int status, string title, string detail) =>
        Results.Problem(detail: detail, statusCode: status, title: title);
}
