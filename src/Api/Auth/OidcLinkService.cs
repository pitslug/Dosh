using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>A link round trip coming back: who started it (from the protected state), who is signed in now, and the validated identity.</summary>
public sealed record OidcLinkAttempt(SessionUser? StartedBy, SessionUser? CurrentSession, OidcIdentity Identity);

/// <summary>A re-authentication round trip coming back, with the validated token's <c>auth_time</c>.</summary>
public sealed record OidcReauthAttempt(SessionUser? StartedBy, SessionUser? CurrentSession, OidcIdentity Identity, DateTimeOffset? AuthTime);

public sealed record OidcUserResult(User? User, OidcRefusal? Refusal, DateTimeOffset? ReauthAt = null)
{
    public static OidcUserResult Ok(User user, DateTimeOffset? reauthAt = null) => new(user, null, reauthAt);
    public static OidcUserResult Refuse(OidcRefusal refusal) => new(null, refusal);
}

/// <summary>
/// "Connect my account". Attaches a validated identity to the user who started the round trip. It never looks a
/// user up from the identity, never creates a user or the first admin, and never changes who is signed in: the
/// browser's current session must belong to the same user with the same session stamp as when the round trip
/// began. On success the user's session stamp changes (ending their other sessions) and the caller re-issues
/// the current session.
/// </summary>
public sealed class OidcLinkService(AppDbContext db, SignInSettingsService settings, SettingsVersionHold hold, ILogger<OidcLinkService> logger)
{
    public async Task<OidcUserResult> LinkAsync(OidcLinkAttempt attempt, CancellationToken ct = default)
    {
        if (attempt.StartedBy is null || attempt.StartedBy != attempt.CurrentSession) return OidcUserResult.Refuse(OidcRefusal.SessionMismatch);
        if (!string.Equals(attempt.Identity.Issuer, settings.Current.Issuer.Value, StringComparison.Ordinal)) return OidcUserResult.Refuse(OidcRefusal.Failed);

        var user = await db.Set<User>().SingleOrDefaultAsync(u => u.Id == attempt.StartedBy.UserId, ct);
        if (user is null || user.IsDisabled || user.SessionStamp != attempt.StartedBy.Stamp) return OidcUserResult.Refuse(OidcRefusal.SessionMismatch);

        var holder = await db.Set<User>().SingleOrDefaultAsync(u => u.OidcIssuer == attempt.Identity.Issuer && u.OidcSubject == attempt.Identity.Subject, ct);
        if (holder is not null && holder.Id != user.Id) return OidcUserResult.Refuse(OidcRefusal.LinkInUse);

        user.OidcIssuer = attempt.Identity.Issuer;
        user.OidcSubject = attempt.Identity.Subject;
        user.EndAllSessions();
        try
        {
            await hold.SaveAsync(db, ct);
        }
        catch (DbUpdateConcurrencyException ex) when (User.ClashedOnAUser(ex))
        {
            db.ChangeTracker.Clear();
            return OidcUserResult.Refuse(OidcRefusal.SessionMismatch); // the password changed meanwhile, which ended this session
        }
        catch (DbUpdateException ex) when (!Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(ex))
        {
            db.ChangeTracker.Clear();
            return OidcUserResult.Refuse(OidcRefusal.LinkInUse); // attached to someone else by a concurrent request
        }
        logger.LogInformation("User {UserId} connected their account to single sign-on.", user.Id);
        return OidcUserResult.Ok(user);
    }
}

/// <summary>
/// Confirms a fresh single-sign-on sign-in for a user whose way in is single sign-on, before a sensitive change.
/// The identity must be the one linked to the user who started the round trip, under the current issuer, and the
/// browser's session must still be that user's. The result's <c>ReauthAt</c> comes from the validated token's
/// <c>auth_time</c>, never from anything the client sends.
/// </summary>
public sealed class OidcReauthService(AppDbContext db, SignInSettingsService settings, TimeProvider time)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    public async Task<OidcUserResult> ConfirmAsync(OidcReauthAttempt attempt, CancellationToken ct = default)
    {
        if (attempt.StartedBy is null || attempt.StartedBy != attempt.CurrentSession) return OidcUserResult.Refuse(OidcRefusal.SessionMismatch);

        var current = settings.Current;
        var user = await db.Set<User>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == attempt.StartedBy.UserId, ct);
        if (user is null || user.IsDisabled || user.SessionStamp != attempt.StartedBy.Stamp) return OidcUserResult.Refuse(OidcRefusal.SessionMismatch);

        var matches = string.Equals(attempt.Identity.Issuer, current.Issuer.Value, StringComparison.Ordinal)
            && current.HasCurrentLink(user)
            && string.Equals(user.OidcSubject, attempt.Identity.Subject, StringComparison.Ordinal);
        if (!matches) return OidcUserResult.Refuse(OidcRefusal.ReauthMismatch);

        var now = time.GetUtcNow();
        if (attempt.AuthTime is not { } authTime || now - authTime > MaxAge) return OidcUserResult.Refuse(OidcRefusal.ReauthNotFresh);

        // A clock ahead of ours must not make the proof last longer than five minutes.
        return OidcUserResult.Ok(user, authTime > now ? now : authTime);
    }
}
