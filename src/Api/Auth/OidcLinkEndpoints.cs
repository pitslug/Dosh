using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>
/// Endpoints for a signed-in user's own single-sign-on link (docs/SPEC.md 4.1a): connect, disconnect, and the
/// re-authentication round trip used as a fresh sign-in by users with no usable password.
/// </summary>
public static class OidcLinkEndpoints
{
    public sealed record UnlinkRequest(string? CurrentPassword);
    public sealed record LinkStartRequest(string? CurrentPassword, string? ReturnUrl);
    public sealed record LinkStartResponse(string Url);

    public static void Map(IEndpointRouteBuilder api)
    {
        // Not anonymous: these act on the signed-in user, so the /api group's sign-in requirement applies.
        api.MapPost("/auth/oidc/link/start", LinkStartAsync);
        api.MapGet("/auth/oidc/reauth/start", ReauthStartAsync).OnlyOpenedByTheBrowser();
        api.MapPost("/auth/oidc/unlink", UnlinkAsync);
    }

    /// <summary>
    /// Begins "Connect single sign-on" in link mode. Connecting changes who can sign in as this user, so it needs
    /// the same fresh-sign-in proof as a sensitive settings change: a session cookie alone is not enough. A POST,
    /// so the cross-site request guard covers it and no password travels in a URL. Returns the provider address
    /// for the browser to go to; the state in it is bound to this session.
    /// </summary>
    private static async Task<IResult> LinkStartAsync(LinkStartRequest body, HttpContext http, SignInSettingsService settings, AppDbContext db,
        FreshSignIn fresh, CancellationToken ct)
    {
        var current = settings.Current;
        if (!current.OidcEnabled) return AuthEndpoints.OidcNotSetUp();
        if (OidcSetup.NeedsHttps(http.Request)) return OidcSetup.NeedsHttpsProblem();
        var (session, user) = await SignedInAsync(http, db, ct);
        if (session is null || user is null) return Results.Unauthorized();
        if (current.HasCurrentLink(user))
            return AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Already connected", "Your account is already connected to single sign-on.");

        if (await fresh.RequireAsync(http, user, current, FreshStrength.Fresh, body.CurrentPassword, ct) is { } refused) return refused;

        var properties = OidcFlow.ForUser(OidcFlowMode.Link, body.ReturnUrl ?? "/", current.Version, session);
        var url = await AuthEndpoints.ChallengeUrlAsync(http, properties);
        return url is null
            ? AuthEndpoints.Problem(StatusCodes.Status502BadGateway, "Provider unavailable", "Single sign-on could not be started. Try again later.")
            : Results.Ok(new LinkStartResponse(url));
    }

    /// <summary>Begins a re-authentication round trip (<c>max_age=0</c>) for a user whose way in is single sign-on.</summary>
    private static async Task<IResult> ReauthStartAsync(string? returnUrl, HttpContext http, SignInSettingsService settings, AppDbContext db, CancellationToken ct)
    {
        var current = settings.Current;
        if (!current.OidcEnabled) return AuthEndpoints.OidcNotSetUp();
        // Back to where it came from, never /login: the person is signed in.
        if (OidcSetup.NeedsHttps(http.Request)) return Results.Redirect(OidcSetup.FailureTarget(OidcFlowMode.Reauth, returnUrl ?? "/", OidcSetup.ErrorNeedsHttps));
        var (session, user) = await SignedInAsync(http, db, ct);
        if (session is null || user is null) return Results.Unauthorized();
        if (!current.HasCurrentLink(user))
            return AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Not connected", "Your account is not connected to single sign-on.");

        return await AuthEndpoints.ChallengeAsync(http, OidcFlow.ForUser(OidcFlowMode.Reauth, returnUrl ?? "/", current.Version, session), OidcFlowMode.Reauth);
    }

    /// <summary>Removes the signed-in user's link, unless that would leave them unable to sign in.</summary>
    private static async Task<IResult> UnlinkAsync(UnlinkRequest body, HttpContext http, SignInSettingsService settings, AppDbContext db,
        FreshSignIn fresh, SessionStore sessions, ILogger<OidcLinkService> logger, CancellationToken ct)
    {
        var (session, user) = await SignedInAsync(http, db, ct);
        if (session is null || user is null) return Results.Unauthorized();
        if (user.OidcSubject is null)
            return AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Not connected", "Your account is not connected to single sign-on.");

        var current = settings.Current;
        if (!(current.PasswordEnabled.Value && user.PasswordHash is not null))
            return AuthEndpoints.Problem(StatusCodes.Status409Conflict, "You would be locked out",
                "Disconnecting would leave you no way to sign in. You need a password, with password sign-in turned on, first.");

        if (await fresh.RequireAsync(http, user, current, FreshStrength.Fresh, body.CurrentPassword, ct) is { } refused) return refused;

        var others = await AuthEndpoints.OtherSessionIdsAsync(http, db, user.Id, ct); // read before the stamp save
        user.OidcIssuer = null;
        user.OidcSubject = null;
        user.EndAllSessions();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex) when (User.ClashedOnAUser(ex))
        {
            db.ChangeTracker.Clear();
            return User.PasswordChangedMeanwhile("Your password was changed by another request while this was being saved. Nothing was saved.");
        }
        await AuthEndpoints.ReissueAsync(http, user, sessions, others); // this browser stays signed in; every other session ends
        logger.LogInformation("User {UserId} disconnected their account from single sign-on.", user.Id);
        return Results.NoContent();
    }

    private static async Task<(SessionUser? Session, User? User)> SignedInAsync(HttpContext http, AppDbContext db, CancellationToken ct)
    {
        var session = OidcFlow.FromPrincipal(http.User);
        if (session is null) return (null, null);
        var user = await db.Set<User>().SingleOrDefaultAsync(u => u.Id == session.UserId, ct);
        return user is null || user.SessionStamp != session.Stamp ? (null, null) : (session, user);
    }
}
