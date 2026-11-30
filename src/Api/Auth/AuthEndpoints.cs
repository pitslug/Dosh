using Budgeting.Api.Data;
using Budgeting.Api.Logging;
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
    /// <summary><c>oidcIconUrl</c> is the single sign-on button's icon (4.1c), shown whether or not single sign-on is on yet.</summary>
    public sealed record ConfigResponse(string AppName, bool PasswordEnabled, bool OidcEnabled, string OidcLabel, bool NeedsSetup, string? OidcIconUrl);
    /// <summary><c>hasOidc</c> is true only for a link under the current issuer, as in <c>GET /users</c>.</summary>
    public sealed record MeResponse(Guid Id, string Username, string DisplayName, bool IsAdmin, bool HasPassword, bool HasOidc, DateTimeOffset? LastSignedInAt)
    {
        public static MeResponse From(User u, SignInSnapshot settings) =>
            new(u.Id, u.Username, u.DisplayName, u.IsAdmin, u.PasswordHash is not null, settings.HasCurrentLink(u), u.LastSignedInAt);
    }

    /// <summary>
    /// <c>PATCH /auth/me</c>. Only these can change; anything else in the body is ignored. A null or absent
    /// <c>password</c> means no change, so nothing sent here can clear a password.
    /// </summary>
    public sealed record UpdateMeRequest(string? DisplayName, string? Password, string? CurrentPassword);

    public static void Map(IEndpointRouteBuilder api)
    {
        // Each anonymous endpoint opts out individually: an AllowAnonymous on the group would also cover /me.
        var auth = api.MapGroup("/auth");
        auth.MapGet("/config", GetConfigAsync).AllowAnonymous();
        auth.MapPost("/setup", SetupAsync).AllowAnonymous();
        auth.MapPost("/login", LoginAsync).AllowAnonymous();
        auth.MapPost("/logout", (Delegate)LogoutAsync).AllowAnonymous(); // cast: otherwise it binds as a RequestDelegate and the result is dropped
        auth.MapGet("/me", MeAsync);
        auth.MapPatch("/me", UpdateMeAsync);
        auth.MapGet("/oidc/start", StartOidcAsync).AllowAnonymous();
    }

    private static async Task<ConfigResponse> GetConfigAsync(IOptions<AuthSettings> environment, SignInSettingsService settings, FirstUserSetup firstUser,
        AppDbContext db, CancellationToken ct)
    {
        var s = settings.Current;
        return new ConfigResponse(environment.Value.AppName, s.PasswordEnabled.Value, s.OidcEnabled, s.Label.Value,
            NeedsSetup: !await firstUser.IsCompleteAsync(ct), OidcIconUrl: await SignInIconEndpoints.UrlAsync(db, ct));
    }

    private static async Task<IResult> SetupAsync(SetupRequest body, HttpContext http, SignInSettingsService settings,
        FirstUserSetup firstUser, PasswordHasher hasher, PasswordHashingGate gate, TimeProvider time, CancellationToken ct)
    {
        if (!settings.Current.PasswordEnabled.Value)
            return Problem(StatusCodes.Status400BadRequest, "Password sign-in is turned off",
                "Password sign-in is turned off, so the first account is created by signing in with single sign-on.");

        var error = UsernameRules.ValidateUsername(body.Username) ?? UsernameRules.ValidateDisplayName(body.DisplayName) ?? UsernameRules.ValidatePassword(body.Password);
        if (error is not null) return Problem(StatusCodes.Status400BadRequest, "Check the details", error);

        if (await firstUser.IsCompleteAsync(ct)) return SetupAlreadyDone();

        var (ran, hash) = await gate.TryRunAsync(() => hasher.Hash(body.Password!), ct);
        if (!ran) return Busy();

        var user = new User { DisplayName = body.DisplayName!.Trim(), PasswordHash = hash, LastSignedInAt = time.GetUtcNow() };
        user.SetUsername(body.Username!);
        if (!await firstUser.TryCreateFirstAdminAsync(user, ct)) return SetupAlreadyDone();
        AppEvents.FirstAdminCreated(AppEvents.Logger(http, AppEvents.PeopleCategory), user.Id);

        await SignInAsync(http, user);
        return Results.NoContent();
    }

    private static async Task<IResult> LoginAsync(LoginRequest body, HttpContext http, SignInSettingsService settings,
        AppDbContext db, PasswordHasher hasher, PasswordHashingGate gate, LoginThrottle throttle, TimeProvider time, CancellationToken ct)
    {
        if (!settings.Current.PasswordEnabled.Value)
            return Problem(StatusCodes.Status400BadRequest, "Password sign-in is turned off", "Password sign-in is turned off. Use single sign-on.");

        // Reserve the attempt before touching the database or the hasher, so parallel requests cannot outrun the limit.
        var normalised = UsernameRules.Normalise(body.Username ?? "");
        var address = ClientAddress.Of(http);
        var logger = AppEvents.Logger(http, AppEvents.SignInCategory);
        if (!throttle.TryBeginAttempt(normalised, address))
        {
            AppEvents.SignInThrottled(logger, address);
            return Problem(StatusCodes.Status429TooManyRequests, "Too many attempts", "Too many sign-in attempts. Wait a few minutes and try again.");
        }

        var password = body.Password ?? "";
        var (ran, user) = await gate.TryRunAsync(async () =>
        {
            var found = await db.Set<User>().SingleOrDefaultAsync(u => u.NormalisedUsername == normalised, ct);

            // Exactly one hash runs whether or not the user exists or has a password, so timing gives nothing away.
            var storedHash = found?.PasswordHash ?? hasher.DummyHash;
            var passwordMatches = password.Length <= UsernameRules.MaxPasswordLength && hasher.Verify(password, storedHash);
            if (found?.PasswordHash is null || found.IsDisabled || !passwordMatches) return null;

            if (hasher.NeedsRehash(found.PasswordHash)) found.PasswordHash = hasher.Hash(password);
            found.LastSignedInAt = time.GetUtcNow();
            return found;
        }, ct);

        if (!ran)
        {
            throttle.CancelAttempt(normalised, address);
            return Busy();
        }
        if (user is null)
        {
            AppEvents.SignInFailed(logger, address);
            return Problem(StatusCodes.Status401Unauthorized, "Sign-in failed", LoginFailedDetail); // the reservation stands as the failure
        }

        throttle.RecordSuccess(normalised, address);
        await db.SaveChangesAsync(ct); // stores the sign-in time, and a re-hash if one was made
        await SignInAsync(http, user);
        AppEvents.SignInSucceeded(logger, user.Id);
        return Results.NoContent();
    }

    private static async Task<IResult> LogoutAsync(HttpContext http)
    {
        // Only a session being ended is an event; a sign-out with nothing signed in is not.
        if (AuthPrincipal.UserId(http.User) is { } userId) AppEvents.SignedOut(AppEvents.Logger(http, AppEvents.SignInCategory), userId);
        await http.SignOutAsync(AuthNames.CookieScheme);
        return Results.NoContent();
    }

    private static async Task<IResult> MeAsync(HttpContext http, AppDbContext db, SignInSettingsService settings, CancellationToken ct)
    {
        var id = AuthPrincipal.UserId(http.User);
        var user = id is null ? null : await db.Set<User>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == id.Value, ct);
        return user is null ? Results.Unauthorized() : Results.Ok(MeResponse.From(user, settings.Current));
    }

    /// <summary>
    /// The signed-in user changes their own name and password (docs/SPEC.md 4.1b). A name grants nothing, so needs no
    /// proof. A password needs a fresh sign-in, as an admin setting one does, and is refused while password sign-in is
    /// off. All or nothing: everything is checked before anything is changed. A new password ends the user's other
    /// sessions and re-issues this one; it does not move <see cref="User.LastSignedInAt"/>.
    /// </summary>
    private static async Task<IResult> UpdateMeAsync(UpdateMeRequest body, HttpContext http, AppDbContext db, SignInSettingsService settings,
        FreshSignIn fresh, PasswordHasher hasher, PasswordHashingGate gate, CancellationToken ct)
    {
        var id = AuthPrincipal.UserId(http.User);
        var user = id is null ? null : await db.Set<User>().SingleOrDefaultAsync(u => u.Id == id.Value, ct);
        if (user is null) return Results.Unauthorized();

        var error = (body.DisplayName is null ? null : UsernameRules.ValidateDisplayName(body.DisplayName))
            ?? (body.Password is null ? null : UsernameRules.ValidatePassword(body.Password));
        if (error is not null) return Problem(StatusCodes.Status400BadRequest, "Check the details", error);

        string? newHash = null;
        if (body.Password is not null)
        {
            var current = settings.Current;
            if (!current.PasswordEnabled.Value)
                return Problem(StatusCodes.Status409Conflict, "Password sign-in is turned off", "Password sign-in is turned off, so a password cannot be set.");
            if (await fresh.RequireAsync(http, user, current, body.CurrentPassword, ct) is { } refused) return refused;

            var (ran, hash) = await gate.TryRunAsync(() => hasher.Hash(body.Password), ct);
            if (!ran) return Busy();
            newHash = hash;
        }

        if (body.DisplayName is not null) user.DisplayName = body.DisplayName.Trim();
        if (newHash is not null)
        {
            user.PasswordHash = newHash;
            user.EndAllSessions();
        }
        await db.SaveChangesAsync(ct);
        if (newHash is not null) await SignInAsync(http, user); // this browser stays signed in; every other session ends
        return Results.Ok(MeResponse.From(user, settings.Current));
    }

    private static async Task<IResult> StartOidcAsync(string? returnUrl, HttpContext http, SignInSettingsService settings)
    {
        var current = settings.Current;
        if (!current.OidcEnabled) return OidcNotSetUp();
        return await ChallengeAsync(http, OidcFlow.SignInProperties(returnUrl ?? "/", current.Version), OidcFlowMode.SignIn);
    }

    /// <summary>
    /// Starts a round trip to the provider. If the provider cannot be used (unreachable, or its discovery document
    /// names another issuer) the browser is sent back with the generic code instead of an error page.
    /// </summary>
    internal static async Task<IResult> ChallengeAsync(HttpContext http, AuthenticationProperties properties, OidcFlowMode mode)
    {
        try
        {
            await http.ChallengeAsync(AuthNames.OidcScheme, properties);
            return Results.Empty;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !http.Response.HasStarted)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AuthEndpoints))
                .LogWarning("Single sign-on could not start ({FailureType}).", ex.GetType().Name);
            return Results.Redirect(OidcSetup.FailureTarget(mode, properties.RedirectUri, OidcSetup.ErrorFailed));
        }
    }

    /// <summary>
    /// Prepares a round trip but answers with the provider address instead of redirecting, for a start endpoint
    /// called by the web client with fetch. The correlation and nonce cookies are still set on this response.
    /// Returns null if the provider cannot be used.
    /// </summary>
    internal static async Task<string?> ChallengeUrlAsync(HttpContext http, AuthenticationProperties properties)
    {
        try
        {
            await http.ChallengeAsync(AuthNames.OidcScheme, properties);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !http.Response.HasStarted)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AuthEndpoints))
                .LogWarning("Single sign-on could not start ({FailureType}).", ex.GetType().Name);
            return null;
        }
        var location = http.Response.Headers.Location.ToString();
        http.Response.Headers.Remove("Location");
        http.Response.StatusCode = StatusCodes.Status200OK;
        return string.IsNullOrEmpty(location) ? null : location;
    }

    internal static IResult OidcNotSetUp() =>
        Problem(StatusCodes.Status404NotFound, "Single sign-on is not set up", "Single sign-on is not set up on this server.");

    internal static Task SignInAsync(HttpContext http, User user) =>
        http.SignInAsync(AuthNames.CookieScheme, AuthPrincipal.Create(user), new AuthenticationProperties { IsPersistent = true });

    private static IResult SetupAlreadyDone() =>
        Problem(StatusCodes.Status409Conflict, "Already set up", "This server already has its first account. Sign in instead.");

    /// <summary>Every password-hashing slot stayed busy for the whole wait.</summary>
    internal static IResult Busy() =>
        Problem(StatusCodes.Status429TooManyRequests, "Server busy", "The server is busy. Try again in a moment.");

    internal static IResult Problem(int status, string title, string detail) =>
        Results.Problem(detail: detail, statusCode: status, title: title);
}
