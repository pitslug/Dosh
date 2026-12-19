using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>
/// What a validated OIDC sign-in tells us. <see cref="Issuer"/> and <see cref="Subject"/> are the identity.
/// The other two are standard OIDC claims used only to name an automatically created account.
/// </summary>
public sealed record OidcIdentity(string Issuer, string Subject, string? PreferredUsername, string? Name);

public enum OidcRefusal
{
    /// <summary>No user has this identity and automatic account creation is off.</summary>
    NoAccount,

    /// <summary>The user exists but has been disabled.</summary>
    Disabled,

    /// <summary>Nobody has an account yet and password sign-in is on, so the first account must come from <c>/auth/setup</c>.</summary>
    SetupRequired,

    /// <summary>The round trip was started under settings that have since changed.</summary>
    SettingsChanged,

    /// <summary>Linking: the identity is already attached to another user.</summary>
    LinkInUse,

    /// <summary>Linking or re-authentication: the browser's current session is not the one that started the round trip.</summary>
    SessionMismatch,

    /// <summary>Re-authentication: the identity is not the one linked to the signed-in user.</summary>
    ReauthMismatch,

    /// <summary>Re-authentication: the provider did not report a recent sign-in time.</summary>
    ReauthNotFresh,

    /// <summary>Anything else, including a token whose issuer is not the configured one.</summary>
    Failed,

    /// <summary>Joining: the invite is unknown, expired, used, cancelled, or its creator is no longer an enabled administrator.</summary>
    InviteInvalid,

    /// <summary>Joining: the chosen username was taken during the round trip. The invite is still usable.</summary>
    InviteUsernameTaken,
}

/// <summary><c>SessionId</c> is the session <see cref="SessionStore.Start"/> began for a signed-in user, for the ticket.</summary>
public sealed record OidcSignInResult(User? User, OidcRefusal? Refusal, Guid? SessionId = null)
{
    public static OidcSignInResult SignIn(User user, Guid sessionId) => new(user, null, sessionId);
    public static OidcSignInResult Refuse(OidcRefusal refusal) => new(null, refusal);
}

/// <summary>
/// Turns a validated OIDC identity into a user, or refuses it. Kept apart from the OIDC handler so the
/// account rules can be tested without an identity provider. The rules, in order:
/// <list type="number">
/// <item>Refuse an identity whose issuer is not exactly the configured issuer.</item>
/// <item>Look the user up by (issuer, subject) and by nothing else. Never by username or email.</item>
/// <item>If setup is not complete: with password sign-in on, refuse (the owner creates the first account through
/// <c>/auth/setup</c>, so a stranger at the provider cannot claim the instance first); with it off, this identity
/// becomes the first admin, whatever <c>OIDC_AUTO_CREATE</c> says.</item>
/// <item>Otherwise create a non-admin account only if <c>OIDC_AUTO_CREATE</c> is true; if not, refuse.</item>
/// </list>
/// </summary>
public sealed class OidcAccountService(AppDbContext db, FirstUserSetup firstUser, SignInSettingsService settings, SettingsVersionHold hold, TimeProvider time, ILogger<OidcAccountService> logger)
{
    /// <summary>
    /// Resolves the identity to a user who may sign in. Every successful result starts a session through
    /// <see cref="SessionStore.Start"/> (which sets <see cref="User.LastSignedInAt"/>) in its one save; a refusal starts none.
    /// Where a save is cleared and another user object tried, the session is started again for the one finally saved.
    /// </summary>
    public async Task<OidcSignInResult> ResolveAsync(OidcIdentity identity, CancellationToken ct = default)
    {
        var current = settings.Current;
        if (!string.Equals(identity.Issuer, current.Issuer.Value, StringComparison.Ordinal)) return OidcSignInResult.Refuse(OidcRefusal.Failed);

        var existing = await FindAsync(identity, ct);
        if (existing is not null) return await SignInExistingAsync(existing, ct);

        if (!await firstUser.IsCompleteAsync(ct))
        {
            if (current.PasswordEnabled.Value)
            {
                logger.LogWarning("A single sign-on attempt was refused because the first account has not been created through set-up yet.");
                return OidcSignInResult.Refuse(OidcRefusal.SetupRequired);
            }
            var admin = await NewUserAsync(identity, ct);
            var adminSession = SessionStore.Start(db, admin, time.GetUtcNow()); // cleared with the user if set-up was lost
            if (await firstUser.TryCreateFirstAdminAsync(admin, ct))
            {
                logger.LogInformation("The first single sign-on user was created as the administrator.");
                return OidcSignInResult.SignIn(admin, adminSession);
            }
            // Another attempt completed setup first. Fall through to the normal rules.
        }

        if (!current.AutoCreate.Value)
        {
            logger.LogWarning("A single sign-on identity with no account here was refused because automatic account creation is off.");
            return OidcSignInResult.Refuse(OidcRefusal.NoAccount);
        }

        var user = await NewUserAsync(identity, ct);
        db.Add(user);
        var sessionId = SessionStore.Start(db, user, time.GetUtcNow());
        try
        {
            await hold.SaveAsync(db, ct);
        }
        catch (DbUpdateException ex) when (!Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(ex))
        {
            // Most likely the same identity signing in twice at once: use the account the other request made.
            db.ChangeTracker.Clear();
            var raced = await FindAsync(identity, ct);
            if (raced is null) throw;
            return await SignInExistingAsync(raced, ct);
        }
        logger.LogInformation("A single sign-on account was created automatically.");
        return OidcSignInResult.SignIn(user, sessionId);
    }

    private async Task<OidcSignInResult> SignInExistingAsync(User user, CancellationToken ct)
    {
        if (user.IsDisabled) return OidcSignInResult.Refuse(OidcRefusal.Disabled);
        var sessionId = SessionStore.Start(db, user, time.GetUtcNow());
        try
        {
            await hold.SaveAsync(db, ct);
        }
        catch (DbUpdateConcurrencyException ex) when (User.ClashedOnAUser(ex))
        {
            // The person's password changed after their row was read: that ended every session, so this one is not started.
            db.ChangeTracker.Clear();
            return OidcSignInResult.Refuse(OidcRefusal.Failed);
        }
        return OidcSignInResult.SignIn(user, sessionId);
    }

    private Task<User?> FindAsync(OidcIdentity identity, CancellationToken ct) =>
        db.Set<User>().SingleOrDefaultAsync(u => u.OidcIssuer == identity.Issuer && u.OidcSubject == identity.Subject, ct);

    private Task<bool> UsernameTakenAsync(string username, CancellationToken ct)
    {
        var normalised = UsernameRules.Normalise(username);
        return db.Set<User>().AnyAsync(u => u.NormalisedUsername == normalised, ct);
    }

    /// <summary>A new non-admin user for this identity, with a free username derived from the claims.</summary>
    private async Task<User> NewUserAsync(OidcIdentity identity, CancellationToken ct)
    {
        var baseName = UsernameRules.Sanitise(identity.PreferredUsername) ?? UsernameRules.Sanitise(identity.Name) ?? "user";
        var username = baseName;
        for (var n = 2; await UsernameTakenAsync(username, ct); n++)
            username = $"{baseName}-{n}";

        var displayName = string.IsNullOrWhiteSpace(identity.Name) ? username : identity.Name.Trim();
        if (displayName.Length > UsernameRules.MaxDisplayNameLength) displayName = displayName[..UsernameRules.MaxDisplayNameLength];

        var user = new User { DisplayName = displayName, OidcIssuer = identity.Issuer, OidcSubject = identity.Subject };
        user.SetUsername(username);
        return user;
    }
}
