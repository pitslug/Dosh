using Budgeting.Api.About;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Budgeting.Api.PhoneWeb;
using Budgeting.Api.WebClient;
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
    /// <summary><c>code</c> is asked for (<c>second_factor_needed</c>) after the password was right, of someone with two-step sign-in on.</summary>
    public sealed record LoginRequest(string? Username, string? Password, string? Code = null)
    {
        /// <summary>Never the password or the code.</summary>
        public override string ToString() => nameof(LoginRequest);
    }
    /// <summary>The one message for every refused swap of the phone app's code, whatever the cause.</summary>
    public const string AppCodeRefusedDetail = "That sign-in has expired or was already used. Start again.";

    public sealed record AppSessionRequest(string? Code, string? Verifier);
    /// <summary>
    /// <c>oidcIconUrl</c> is the single sign-on button's icon (4.1c), shown whether or not single sign-on is on yet.
    /// <c>appSignIn</c> is always true: a server too old to hand a single sign-on to the phone app does not send it (4.41).
    /// <c>phoneVersion</c> is true when the web root holds the phone version's page (4.44); the website reads it.
    /// </summary>
    public sealed record ConfigResponse(string AppName, bool PasswordEnabled, bool OidcEnabled, string OidcLabel, bool NeedsSetup, string? OidcIconUrl, bool AppSignIn,
        bool PhoneVersion);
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
        // Each anonymous endpoint opts out individually: an AllowAnonymous on the group would also cover /me. One that takes a
        // body has the small limit (docs/SPEC.md 4, "Request sizes"; BodyLimitTests).
        var auth = api.MapGroup("/auth");
        auth.MapGet("/config", GetConfigAsync).AllowAnonymous();
        auth.MapPost("/setup", SetupAsync).AllowAnonymous().WithBodyLimit(BodyLimits.Anonymous);
        auth.MapPost("/login", LoginAsync).AllowAnonymous().WithBodyLimit(BodyLimits.Anonymous);
        auth.MapPost("/logout", LogoutAsync).AllowAnonymous().WithBodyLimit(BodyLimits.Anonymous);
        auth.MapPost("/logout/everywhere", LogoutEverywhereAsync);
        auth.MapGet("/me", MeAsync);
        auth.MapPatch("/me", UpdateMeAsync);
        auth.MapGet("/oidc/start", StartOidcAsync).AllowAnonymous().OnlyOpenedByTheBrowser();
        auth.MapPost("/app/session", AppSessionAsync).AllowAnonymous().WithBodyLimit(BodyLimits.Anonymous);
    }

    private static async Task<ConfigResponse> GetConfigAsync(IOptions<AuthSettings> environment, SignInSettingsService settings, FirstUserSetup firstUser,
        AppDbContext db, IWebHostEnvironment host, CancellationToken ct)
    {
        var s = settings.Current;
        return new ConfigResponse(environment.Value.AppName, s.PasswordEnabled.Value, s.OidcEnabled, s.Label.Value,
            NeedsSetup: !await firstUser.IsCompleteAsync(ct), OidcIconUrl: await SignInIconEndpoints.UrlAsync(db, ct), AppSignIn: true,
            PhoneVersion: PhoneWeb.PhoneWebFeature.Holds(host));
    }

    private static async Task<IResult> SetupAsync(SetupRequest body, HttpContext http, SignInSettingsService settings,
        FirstUserSetup firstUser, AppDbContext db, PasswordHasher hasher, PasswordHashingGate gate, TimeProvider time, CancellationToken ct)
    {
        if (!settings.Current.PasswordEnabled.Value)
            return Problem(StatusCodes.Status400BadRequest, "Password sign-in is turned off",
                "Password sign-in is turned off, so the first account is created by signing in with single sign-on.");

        var error = UsernameRules.ValidateUsername(body.Username) ?? UsernameRules.ValidateDisplayName(body.DisplayName) ?? UsernameRules.ValidateNewPassword(body.Password, body.Username, body.DisplayName);
        if (error is not null) return Problem(StatusCodes.Status400BadRequest, "Check the details", error);

        if (await firstUser.IsCompleteAsync(ct)) return SetupAlreadyDone();

        var (ran, hash) = await gate.TryRunAsync(() => hasher.Hash(body.Password!), ct);
        if (!ran) return Busy();

        var user = new User { DisplayName = body.DisplayName!.Trim(), PasswordHash = hash };
        user.SetUsername(body.Username!);
        var sessionId = SessionStore.Start(db, user, time.GetUtcNow()); // saved with the user, or cleared with it
        if (!await firstUser.TryCreateFirstAdminAsync(user, ct)) return SetupAlreadyDone();
        AppEvents.FirstAdminCreated(AppEvents.Logger(http, AppEvents.PeopleCategory), user.Id);

        await SignInAsync(http, user, sessionId);
        AppEvents.SignInSucceeded(AppEvents.Logger(http, AppEvents.SignInCategory), user.Id, ClientAddress.Of(http));
        return Results.NoContent();
    }

    private static async Task<IResult> LoginAsync(LoginRequest body, HttpContext http, SignInSettingsService settings,
        AppDbContext db, PasswordHasher hasher, PasswordHashingGate gate, LoginThrottle throttle, SecondFactorService factors, InstallSettings install, TimeProvider time, CancellationToken ct)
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
        if (normalised.Length > UsernameRules.MaxLength)
        {
            // No account can have this name: the wrong-password answer, with no database or hashing work, counted against
            // the address alone (the throttle keeps no key for it).
            AppEvents.SignInFailed(logger, address);
            return Problem(StatusCodes.Status401Unauthorized, "Sign-in failed", LoginFailedDetail);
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

        // Only now, so a wrong password answers the same whether or not the person has two-step sign-in, and reads nothing of it.
        if (await factors.IsOnAsync(user.Id, ct))
        {
            // The password was right, whatever becomes of the code: codes have a limit of their own, and wrong ones must not
            // shut out the backup code their refusal says to use. The address keeps this attempt.
            throttle.RecordSuccess(normalised, address);
            if (string.IsNullOrWhiteSpace(body.Code)) return SecondFactorProblem.Needed();
            switch (await factors.SpendAsync(user.Id, body.Code, CodePurpose.SignIn, address, ct))
            {
                case CodeOutcome.Right:
                    break;
                case CodeOutcome.Unreadable:
                    return SecondFactorProblem.Unreadable();
                case CodeOutcome.TooMany:
                    return SecondFactorProblem.Tries();
                default:
                    return SecondFactorProblem.Wrong(StatusCodes.Status401Unauthorized);
            }
        }

        var sessionId = SessionStore.Start(db, user, time.GetUtcNow());
        try
        {
            // Stores the session, the sign-in time and a re-hash if one was made, only while the password checked is still the
            // stored one (PasswordRevision is a concurrency token): a password changed meanwhile wins, and this sign-in fails.
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex) when (User.ClashedOnAUser(ex))
        {
            db.ChangeTracker.Clear();
            AppEvents.SignInFailed(logger, address);
            return Problem(StatusCodes.Status401Unauthorized, "Sign-in failed", LoginFailedDetail); // the reservation stands as the failure
        }
        throttle.RecordSuccess(normalised, address);
        await SignInAsync(http, user, sessionId);
        AppEvents.SignInSucceeded(logger, user.Id, address);
        // The address may have been another program's before (docs/SPEC.md 4.34 "Pages left behind").
        if (install.Kind == InstallKind.Windows) ServiceWorkerFeature.ClearCache(http.Response);
        return Results.NoContent();
    }

    /// <summary>
    /// Ends this session (docs/SPEC.md 4.1d): its row is removed, so a copied cookie stops working too, then the cookie is
    /// cleared. Anonymous and always 204. A cookie that failed validation has already been turned away: nothing to remove.
    /// </summary>
    private static async Task<IResult> LogoutAsync(HttpContext http, AppDbContext db)
    {
        // Never the request's token: a tab closed mid-request must not leave the session alive.
        var ct = CancellationToken.None;
        // Only a session being ended is an event; a sign-out with nothing signed in is not.
        if (AuthPrincipal.UserId(http.User) is { } userId)
        {
            AppEvents.SignedOut(AppEvents.Logger(http, AppEvents.SignInCategory), userId);
            if (AuthPrincipal.SessionId(http.User) is { } sessionId
                && await db.Set<Session>().SingleOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId, ct) is { } row)
            {
                db.Remove(row);
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException)
                {
                    db.ChangeTracker.Clear(); // another request removed it first
                }
            }
        }
        await http.SignOutAsync(AuthNames.CookieScheme);
        return Results.NoContent();
    }

    /// <summary>
    /// Ends every session of the signed-in person, this one included (docs/SPEC.md 4.1d). The stamp change is saved alone,
    /// then the rows whose ids were read before it are removed, so a session a sign-in starts after the stamp save is kept.
    /// Only takes away, so needs no fresh sign-in.
    /// </summary>
    private static async Task<IResult> LogoutEverywhereAsync(HttpContext http, AppDbContext db, SessionStore sessions)
    {
        // Never the request's token: a tab closed mid-request must not leave the sessions alive.
        var ct = CancellationToken.None;
        var id = AuthPrincipal.UserId(http.User);
        var user = id is null ? null : await db.Set<User>().SingleOrDefaultAsync(u => u.Id == id.Value, ct);
        if (user is null) return Results.Unauthorized();

        var ids = await SessionStore.IdsOfAsync(db, user.Id, except: null, ct);
        for (var attempt = 1; ; attempt++)
        {
            user.EndAllSessions();
            try
            {
                await db.SaveChangesAsync(ct);
                break;
            }
            catch (DbUpdateConcurrencyException ex) when (User.ClashedOnAUser(ex))
            {
                if (attempt == 5)
                {
                    // Lost every try: nothing was saved by this request, so say so rather than fail with a 500.
                    db.ChangeTracker.Clear();
                    // Every lost try was a password change, which ended every session, this browser's included: its cookie
                    // goes too, so the next step is the sign-in page rather than a second try that can only answer 401.
                    await http.SignOutAsync(AuthNames.CookieScheme);
                    return User.PasswordChangedMeanwhile("Your password kept changing while this was signing you out everywhere. Nothing was saved; try again.");
                }
                // The password changed after the row was read. This only takes access away, so the row is read again and
                // a stamp of its own saved, and the 204 means every session at that moment has ended.
                db.ChangeTracker.Clear();
                user = await db.Set<User>().SingleOrDefaultAsync(u => u.Id == user.Id, ct);
                if (user is null) return Results.Unauthorized();
            }
        }
        var removed = await sessions.RemoveAsync(ids);
        await http.SignOutAsync(AuthNames.CookieScheme);
        AppEvents.SignedOutEverywhere(AppEvents.Logger(http, AppEvents.SignInCategory), user.Id, removed);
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
        FreshSignIn fresh, PasswordHasher hasher, PasswordHashingGate gate, SessionStore sessions, CancellationToken ct)
    {
        var id = AuthPrincipal.UserId(http.User);
        var user = id is null ? null : await db.Set<User>().SingleOrDefaultAsync(u => u.Id == id.Value, ct);
        if (user is null) return Results.Unauthorized();

        var error = (body.DisplayName is null ? null : UsernameRules.ValidateDisplayName(body.DisplayName))
            ?? (body.Password is null ? null : UsernameRules.ValidateNewPassword(body.Password, user.Username, body.DisplayName ?? user.DisplayName));
        if (error is not null) return Problem(StatusCodes.Status400BadRequest, "Check the details", error);

        string? newHash = null;
        if (body.Password is not null)
        {
            var current = settings.Current;
            if (!current.PasswordEnabled.Value)
                return Problem(StatusCodes.Status409Conflict, "Password sign-in is turned off", "Password sign-in is turned off, so a password cannot be set.");
            if (await fresh.RequireAsync(http, user, current, FreshStrength.Both, body.CurrentPassword, ct) is { } refused) return refused;

            var (ran, hash) = await gate.TryRunAsync(() => hasher.Hash(body.Password), ct);
            if (!ran) return Busy();
            newHash = hash;
        }

        if (body.DisplayName is not null) user.DisplayName = body.DisplayName.Trim();
        List<Guid>? others = null;
        if (newHash is not null)
        {
            others = await OtherSessionIdsAsync(http, db, user.Id, ct); // read before the stamp save
            user.ChangePassword(newHash);
        }
        try
        {
            // Only while the password read at the start is still stored (PasswordRevision is a concurrency token): of two changes
            // made at once the second to save is refused, and the first, which ended every other session, stands.
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex) when (User.ClashedOnAUser(ex))
        {
            db.ChangeTracker.Clear();
            return User.PasswordChangedMeanwhile("Your password was changed by another request while this was being saved. Nothing was saved.");
        }
        if (others is not null) await ReissueAsync(http, user, sessions, others); // this browser stays signed in; every other session ends
        return Results.Ok(MeResponse.From(user, settings.Current));
    }

    /// <summary>
    /// Starts a sign-in. With <c>app</c>, the phone app's challenge (docs/SPEC.md 4.41), every end of the trip but a
    /// challenge of the wrong shape is at the app's own address.
    /// </summary>
    private static async Task<IResult> StartOidcAsync(string? returnUrl, string? app, HttpContext http, SignInSettingsService settings)
    {
        var current = settings.Current;
        if (app is not null)
        {
            if (!AppSignInCodes.IsChallenge(app))
                return Problem(StatusCodes.Status400BadRequest, "Sign-in could not start", "The app's request to sign in could not be read. Go back to the app and try again.");
            // The app shows its button only while single sign-on is on, so finding it off means the settings have changed since.
            if (!current.OidcEnabled) return Results.Redirect(OidcSetup.FailureTarget(OidcFlowMode.App, null, OidcSetup.ErrorSettingsChanged));
            if (OidcSetup.NeedsHttps(http.Request)) return Results.Redirect(OidcSetup.FailureTarget(OidcFlowMode.App, null, OidcSetup.ErrorNeedsHttps));
            return await ChallengeAsync(http, OidcFlow.AppProperties(current.Version, app), OidcFlowMode.App);
        }
        if (!current.OidcEnabled)
        {
            // The phone version stays open for days, so its button can outlast the setting, and a problem body would strand a
            // home-screen app outside its own pages (docs/SPEC.md 4.44).
            return returnUrl == PhoneWebFeature.Start
                ? Results.Redirect(OidcSetup.FailureTarget(OidcFlowMode.SignIn, returnUrl, OidcSetup.ErrorSettingsChanged))
                : OidcNotSetUp();
        }
        if (OidcSetup.NeedsHttps(http.Request)) return Results.Redirect(OidcSetup.FailureTarget(OidcFlowMode.SignIn, returnUrl, OidcSetup.ErrorNeedsHttps));
        return await ChallengeAsync(http, OidcFlow.SignInProperties(returnUrl ?? "/", current.Version), OidcFlowMode.SignIn);
    }

    /// <summary>
    /// Swaps the phone app's code for the session its round trip started (docs/SPEC.md 4.41). The code is taken out before
    /// anything is checked, so a wrong guess spends it. Every refusal is the same.
    /// </summary>
    private static async Task<IResult> AppSessionAsync(AppSessionRequest body, HttpContext http, AppSignInCodes codes, AppDbContext db, CancellationToken ct)
    {
        if (codes.Take(body.Code) is not { } signIn || !AppSignInCodes.Matches(body.Verifier, signIn.Challenge)) return AppCodeRefused();

        var user = await db.Set<User>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == signIn.UserId, ct);
        if (user is null || user.IsDisabled || !string.Equals(user.SessionStamp, signIn.Stamp, StringComparison.Ordinal)) return AppCodeRefused();

        await SignInAsync(http, user, signIn.SessionId);
        AppEvents.AppSignedIn(AppEvents.Logger(http, AppEvents.SignInCategory), user.Id, ClientAddress.Of(http));
        return Results.NoContent();
    }

    private static IResult AppCodeRefused() =>
        Results.Problem(title: "Sign-in did not complete", detail: AppCodeRefusedDetail, statusCode: StatusCodes.Status400BadRequest,
            extensions: new Dictionary<string, object?> { ["code"] = "app_code_refused" });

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

    /// <summary>Writes the cookie for a session that <see cref="SessionStore.Start"/> began in the save just made.</summary>
    internal static Task SignInAsync(HttpContext http, User user, Guid sessionId) =>
        http.SignInAsync(AuthNames.CookieScheme, AuthPrincipal.Create(user, sessionId), new AuthenticationProperties { IsPersistent = true });

    /// <summary>
    /// The ids of the person's session rows other than this browser's. A path that ends every session and re-issues this
    /// one reads them before its stamp save, then hands them to <see cref="ReissueAsync"/>.
    /// </summary>
    internal static Task<List<Guid>> OtherSessionIdsAsync(HttpContext http, AppDbContext db, Guid userId, CancellationToken ct) =>
        SessionStore.IdsOfAsync(db, userId, AuthPrincipal.SessionId(http.User), ct);

    /// <summary>
    /// Re-issues this browser's session with the user's new stamp (docs/SPEC.md 4.1d): the same <c>session_id</c>, no new
    /// row, <see cref="User.LastSignedInAt"/> untouched, <c>reauth_at</c> not carried over. Does nothing to the cookie when the
    /// request has no session id (the test sign-in scheme). Then removes <paramref name="otherSessions"/>, read before the
    /// stamp save; a failure there is logged and never fails the request, since the stamp has already ended them.
    /// </summary>
    internal static async Task ReissueAsync(HttpContext http, User user, SessionStore sessions, IReadOnlyCollection<Guid> otherSessions)
    {
        if (AuthPrincipal.SessionId(http.User) is { } sessionId)
            await http.SignInAsync(AuthNames.CookieScheme, AuthPrincipal.Create(user, sessionId), new AuthenticationProperties { IsPersistent = true });
        await sessions.RemoveAsync(otherSessions);
    }

    private static IResult SetupAlreadyDone() =>
        Problem(StatusCodes.Status409Conflict, "Already set up", "This server already has its first account. Sign in instead.");

    /// <summary>Every password-hashing slot stayed busy for the whole wait.</summary>
    internal static IResult Busy() =>
        Problem(StatusCodes.Status429TooManyRequests, "Server busy", "The server is busy. Try again in a moment.");

    internal static IResult Problem(int status, string title, string detail) =>
        Results.Problem(detail: detail, statusCode: status, title: title);
}
