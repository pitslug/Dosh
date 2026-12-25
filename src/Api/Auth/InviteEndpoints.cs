using System.Text.Json;
using Budgeting.Api.Budgets;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>
/// Invites (docs/SPEC.md 4.1b): the admin-only <c>/users/invites</c> endpoints and the three anonymous
/// <c>/auth/invites</c> endpoints the join page uses. No endpoint takes a token in its path or query string, and
/// every bad token gets the same 404 from every anonymous endpoint.
/// </summary>
public static class InviteEndpoints
{
    public const string InvalidTitle = "Invite not valid";
    public const string InvalidDetail = "This invite link is not valid. Ask for a new one.";
    public const string SignOutFirstDetail = "Sign out first, then open the invite link again.";

    /// <summary><c>creatorLapsed</c>: whoever made (or last renewed) the link is no longer an enabled administrator in the term it was made in, so it cannot be used; renewing it makes it the renewer's.</summary>
    public sealed record InviteResponse(Guid Id, string DisplayName, bool IsAdmin, DateTimeOffset ExpiresAt, DateTimeOffset CreatedAt, bool IsExpired,
        IReadOnlyList<BudgetGrant> Budgets, bool CreatorLapsed);
    public sealed record CreatedInviteResponse(InviteResponse Invite, string Token);
    /// <summary>
    /// <c>budgets</c>: the budgets the new user will be given when they accept, and the access to each (docs/SPEC.md 4.10, 4.39);
    /// none if absent. <c>budgetIds</c> is the contract before that, read only so that a body still carrying it is refused.
    /// </summary>
    public sealed record CreateInviteRequest(string? DisplayName, bool IsAdmin, string? CurrentPassword, List<BudgetGrantInput?>? Budgets, JsonElement BudgetIds);
    public sealed record RenewInviteRequest(string? CurrentPassword);

    public sealed record LookupRequest(string? Token);
    public sealed record LookupResponse(string DisplayName, string SuggestedUsername, bool PasswordEnabled, bool OidcEnabled, string OidcLabel, string? OidcIconUrl);
    public sealed record AcceptRequest(string? Token, string? Username, string? DisplayName, string? Password);
    public sealed record JoinStartRequest(string? Token, string? Username, string? DisplayName);
    public sealed record JoinStartResponse(string Url);

    public static void Map(IEndpointRouteBuilder api)
    {
        var admin = api.MapGroup("/users/invites").RequireAuthorization(AuthNames.AdminPolicy);
        admin.MapGet("", ListAsync);
        admin.MapPost("", CreateAsync);
        admin.MapPost("/{id:guid}/renew", RenewAsync);
        admin.MapDelete("/{id:guid}", CancelAsync);

        // POST, so a link-preview robot fetching an address can neither probe nor consume an invite.
        var anonymous = api.MapGroup("/auth/invites");
        anonymous.MapPost("/lookup", LookupAsync).AllowAnonymous().WithBodyLimit(BodyLimits.Anonymous);
        anonymous.MapPost("/accept", AcceptAsync).AllowAnonymous().WithBodyLimit(BodyLimits.Anonymous);
        anonymous.MapPost("/oidc/start", JoinStartAsync).AllowAnonymous().WithBodyLimit(BodyLimits.Anonymous);
    }

    private static InviteResponse ToResponse(Invite i, InviteService invites, IReadOnlyList<BudgetGrant> budgets, bool creatorLapsed = false) =>
        new(i.Id, i.DisplayName, i.IsAdmin, i.ExpiresAt, i.CreatedAt, invites.IsExpired(i), budgets, creatorLapsed);

    // ---- Admin ----

    /// <summary>
    /// Newest first, sorted in memory. Reading writes nothing. An invite whose creator fails the check accepting makes (no
    /// longer an enabled administrator, or in another term) is listed with <c>creatorLapsed</c>, so it is not shown as
    /// waiting to be used; renewing it is unchanged and makes it the renewer's.
    /// </summary>
    private static async Task<List<InviteResponse>> ListAsync(AppDbContext db, InviteService invites, CancellationToken ct)
    {
        var all = await db.Set<Invite>().AsNoTracking().ToListAsync(ct);
        var budgets = (await db.Set<InviteBudget>().AsNoTracking().ToListAsync(ct)).ToLookup(b => b.InviteId);
        var admins = await db.Set<User>().AsNoTracking().Where(u => u.IsAdmin && !u.IsDisabled).Select(u => new { u.Id, u.InviteEpoch }).ToDictionaryAsync(u => u.Id, u => u.InviteEpoch, ct);
        return all.OrderByDescending(i => i.CreatedAt).ThenBy(i => i.Id)
            .Select(i => ToResponse(i, invites, BudgetGrants.InOrder(budgets[i.Id], b => BudgetGrant.Of(b.BudgetId, b.CanEdit)),
                creatorLapsed: !(admins.TryGetValue(i.CreatedByUserId, out var epoch) && epoch == i.CreatorEpoch)))
            .ToList();
    }

    /// <summary>A new way in (and perhaps a new administrator), so it needs a fresh sign-in. The token is returned this once.</summary>
    private static async Task<IResult> CreateAsync(CreateInviteRequest body, HttpContext http, AppDbContext db, InviteService invites,
        SignInSettingsService settings, FreshSignIn fresh, ILogger<InviteService> logger, CancellationToken ct)
    {
        if (UsernameRules.ValidateDisplayName(body.DisplayName) is { } error)
            return AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Check the details", error);
        var (budgets, bad) = await BudgetGrants.JudgeAsync(db, body.Budgets, body.BudgetIds, required: false, ct);
        if (bad is not null) return bad;
        if (await UserEndpoints.RequireFreshSignInAsync(http, db, settings, fresh, FreshStrength.Fresh, body.CurrentPassword, ct) is { } refused) return refused;
        if (AuthPrincipal.UserId(http.User) is not { } actingId) return Results.Unauthorized();
        // Read from the row now, so an invite made in the instant of a demotion records the term that demotion ends.
        if (await invites.CreatorEpochAsync(actingId, ct) is not { } epoch) return Results.Unauthorized();

        var token = InviteService.NewToken();
        var now = invites.Now();
        var invite = new Invite
        {
            DisplayName = body.DisplayName!.Trim(),
            IsAdmin = body.IsAdmin,
            TokenHash = InviteService.HashToken(token)!,
            CreatedAt = now,
            ExpiresAt = now + InviteService.Lifetime,
            CreatedByUserId = actingId,
            CreatorEpoch = epoch,
        };
        await invites.RemoveLongExpiredAsync(keep: null, ct);
        db.Add(invite);
        db.AddRange(budgets.Select(b => new InviteBudget { InviteId = invite.Id, BudgetId = b.BudgetId, CanEdit = b.CanEdit }));
        var cutoff = now - InviteService.KeepAfterExpiry;
        try
        {
            await InviteService.SaveRemovingInvitesAsync(db, i => i.ExpiresAt < cutoff, ct);
        }
        catch (DbUpdateException ex) when (budgets.Count > 0 && !Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(ex))
        {
            // A budget on the invite was deleted in the same instant: nothing was saved, so ask to try again.
            db.ChangeTracker.Clear();
            if (await BudgetsFeature.UnknownBudgetAsync(db, budgets.Select(b => b.BudgetId).ToList(), ct) is not null) return BudgetsFeature.TryAgain();
            throw;
        }
        logger.LogInformation("Invite {InviteId} was created by user {UserId}.", invite.Id, actingId);
        return Results.Created($"/api/users/invites/{invite.Id}", new CreatedInviteResponse(ToResponse(invite, invites, budgets), token));
    }

    /// <summary>A new token and a new seven days; the old token stops working. Needs a fresh sign-in, as creating does.</summary>
    private static async Task<IResult> RenewAsync(Guid id, RenewInviteRequest? body, HttpContext http, AppDbContext db, InviteService invites,
        SignInSettingsService settings, FreshSignIn fresh, ILogger<InviteService> logger, CancellationToken ct)
    {
        var invite = await db.Set<Invite>().SingleOrDefaultAsync(i => i.Id == id, ct);
        if (invite is null) return NoSuchInvite();
        if (await UserEndpoints.RequireFreshSignInAsync(http, db, settings, fresh, FreshStrength.Fresh, body?.CurrentPassword, ct) is { } refused) return refused;
        if (AuthPrincipal.UserId(http.User) is not { } actingId) return Results.Unauthorized();
        if (await invites.CreatorEpochAsync(actingId, ct) is not { } epoch) return Results.Unauthorized();

        var token = InviteService.NewToken();
        var now = invites.Now();
        invite.TokenHash = InviteService.HashToken(token)!;
        invite.ExpiresAt = now + InviteService.Lifetime;
        // The renewing admin now holds the only live link, so the invite is as good as they are, in their current term.
        invite.CreatedByUserId = actingId;
        invite.CreatorEpoch = epoch;
        await invites.RemoveLongExpiredAsync(keep: invite.Id, ct);
        var cutoff = now - InviteService.KeepAfterExpiry;
        try
        {
            await InviteService.SaveRemovingInvitesAsync(db, i => i.ExpiresAt < cutoff, ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return NoSuchInvite(); // accepted, renewed or cancelled by another request meanwhile
        }
        logger.LogInformation("Invite {InviteId} was renewed by user {UserId}.", invite.Id, actingId);
        return Results.Ok(new CreatedInviteResponse(ToResponse(invite, invites, await BudgetGrants.OfInviteAsync(db, invite.Id, ct)), token));
    }

    /// <summary>Cancelling only takes away, so needs no fresh sign-in.</summary>
    private static async Task<IResult> CancelAsync(Guid id, InviteService invites, ILogger<InviteService> logger, CancellationToken ct)
    {
        if (!await invites.CancelAsync(id, ct)) return NoSuchInvite();
        logger.LogInformation("Invite {InviteId} was cancelled.", id);
        return Results.NoContent();
    }

    private static IResult NoSuchInvite() =>
        AuthEndpoints.Problem(StatusCodes.Status404NotFound, "Not found", "There is no such invite.");

    // ---- Anonymous ----

    /// <summary>Says what the join page needs. Names nobody: not who sent the invite. Answers a signed-in browser too.</summary>
    private static async Task<IResult> LookupAsync(LookupRequest body, HttpContext http, InviteService invites, InviteThrottle throttle,
        SignInSettingsService settings, AppDbContext db, CancellationToken ct)
    {
        var address = ClientAddress.Of(http);
        if (!throttle.TryBeginAttempt(address)) return Throttled();

        var invite = await invites.FindUsableAsync(body.Token, ct);
        if (invite is null) return Invalid(); // the reservation stands
        throttle.Release(address);

        var current = settings.Current;
        return Results.Ok(new LookupResponse(invite.DisplayName, await invites.SuggestUsernameAsync(invite.DisplayName, ct),
            current.PasswordEnabled.Value, current.OidcEnabled, current.Label.Value, await SignInIconEndpoints.UrlAsync(db, ct)));
    }

    /// <summary>
    /// Accepts with a password. Order: reserve; refuse a signed-in browser; check the invite; validate; refuse if
    /// password sign-in is off; refuse a username in use; hash (busy gate: 429, nothing consumed); then the one save.
    /// Neither an invalid token nor a taken username costs a hash. The reservation is given back only when the token
    /// was never judged (a signed-in browser), no work was done (a busy gate, or after a valid token a password refused as it
    /// stands: a few poor choices must not lock a household out), or the account was created; every other
    /// answer, including any other 400 or a 409 after a valid token, counts against the limit, so a valid link cannot be used to
    /// keep the hasher busy.
    /// </summary>
    private static async Task<IResult> AcceptAsync(AcceptRequest body, HttpContext http, InviteService invites, InviteThrottle throttle,
        SignInSettingsService settings, PasswordHasher hasher, PasswordHashingGate gate, CancellationToken ct)
    {
        var address = ClientAddress.Of(http);
        if (!throttle.TryBeginAttempt(address)) return Throttled();
        if (IsSignedIn(http))
        {
            throttle.Release(address);
            return SignOutFirst();
        }

        var invite = await invites.FindUsableAsync(body.Token, ct);
        if (invite is null) return Invalid();

        var error = UsernameRules.ValidateUsername(body.Username)
            ?? (body.DisplayName is null ? null : UsernameRules.ValidateDisplayName(body.DisplayName));
        if (error is null && UsernameRules.ValidateNewPassword(body.Password, body.Username, body.DisplayName ?? invite.DisplayName) is { } weak)
        {
            throttle.Release(address);
            error = weak;
        }
        if (error is not null) return AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Check the details", error);

        if (!settings.Current.PasswordEnabled.Value)
            return AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Password sign-in is turned off",
                "Password sign-in is turned off. Use single sign-on to accept this invite.");

        var username = body.Username!.Trim();
        if (await invites.UsernameTakenAsync(username, ct)) return UsernameTaken(); // the save checks again, as the race guard

        var (ran, hash) = await gate.TryRunAsync(() => hasher.Hash(body.Password!), ct);
        if (!ran)
        {
            throttle.Release(address);
            return AuthEndpoints.Busy();
        }

        var result = await invites.CreateAccountAsync(invite.Id, invite.TokenHash, username, body.DisplayName ?? invite.DisplayName,
            hash, identity: null, ct);
        switch (result.Outcome)
        {
            case InviteOutcome.Created:
                throttle.Release(address);
                await AuthEndpoints.SignInAsync(http, result.User!, result.SessionId!.Value);
                AppEvents.SignInSucceeded(AppEvents.Logger(http, AppEvents.SignInCategory), result.User!.Id, address);
                return Results.NoContent();
            case InviteOutcome.UsernameTaken:
                return UsernameTaken();
            case InviteOutcome.TryAgain:
                return AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Not saved",
                    "This clashed with another change saved at the same time. Nothing was saved; try again.");
            default:
                return Invalid();
        }
    }

    /// <summary>
    /// Begins accepting with single sign-on: a <c>Join</c> round trip with <c>max_age=0</c>, whose protected state
    /// carries the invite and the chosen names. Answers with the provider address for the browser to go to.
    /// </summary>
    private static async Task<IResult> JoinStartAsync(JoinStartRequest body, HttpContext http, InviteService invites, InviteThrottle throttle,
        SignInSettingsService settings, CancellationToken ct)
    {
        var address = ClientAddress.Of(http);
        if (!throttle.TryBeginAttempt(address)) return Throttled();
        if (IsSignedIn(http))
        {
            throttle.Release(address); // the token was never judged
            return SignOutFirst();
        }

        // The reservation is given back only once the round trip starts (as Accept gives it back only once the account is
        // made): every other answer after a valid token, a taken username included, counts against the limit.
        var invite = await invites.FindUsableAsync(body.Token, ct);
        if (invite is null) return Invalid();

        var current = settings.Current;
        if (!current.OidcEnabled) return AuthEndpoints.OidcNotSetUp();
        if (OidcSetup.NeedsHttps(http.Request)) return OidcSetup.NeedsHttpsProblem();

        var error = UsernameRules.ValidateUsername(body.Username)
            ?? (body.DisplayName is null ? null : UsernameRules.ValidateDisplayName(body.DisplayName));
        if (error is not null) return AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Check the details", error);
        var username = body.Username!.Trim();
        if (await invites.UsernameTakenAsync(username, ct)) return UsernameTaken();

        var join = new JoinRequest(invite.Id, invite.TokenHash, username, (body.DisplayName ?? invite.DisplayName).Trim());
        var url = await AuthEndpoints.ChallengeUrlAsync(http, OidcFlow.JoinProperties(current.Version, join));
        if (url is null) return AuthEndpoints.Problem(StatusCodes.Status502BadGateway, "Provider unavailable", "Single sign-on could not be started. Try again later.");
        throttle.Release(address);
        return Results.Ok(new JoinStartResponse(url));
    }

    /// <summary>The request carries a valid session. A stale or invalid cookie has already been turned away by the cookie handler.</summary>
    private static bool IsSignedIn(HttpContext http) => http.User.Identity?.IsAuthenticated == true;

    private static IResult Invalid() => AuthEndpoints.Problem(StatusCodes.Status404NotFound, InvalidTitle, InvalidDetail);

    private static IResult SignOutFirst() => AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Signed in", SignOutFirstDetail);

    private static IResult Throttled() =>
        AuthEndpoints.Problem(StatusCodes.Status429TooManyRequests, "Too many attempts", "Too many sign-in attempts. Wait a few minutes and try again.");

    private static IResult UsernameTaken() =>
        AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Username in use", "That username is already in use.");
}
