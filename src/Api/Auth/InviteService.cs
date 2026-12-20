using System.Security.Cryptography;
using System.Text;
using Budgeting.Api.Data;
using Budgeting.Api.Budgets;
using Microsoft.EntityFrameworkCore;
using BudgetRow = Budgeting.Api.Budgets.Budget;

namespace Budgeting.Api.Auth;

public enum InviteOutcome
{
    Created,

    /// <summary>Unknown, expired, used, cancelled, or made by someone no longer an enabled administrator. One answer for all.</summary>
    InviteInvalid,

    /// <summary>The chosen username is in use. The invite was not consumed.</summary>
    UsernameTaken,

    /// <summary><c>Join</c>: the identity already belongs to a user. The invite was not consumed.</summary>
    LinkInUse,

    /// <summary>A budget on the invite was deleted in the instant before the save. Nothing was saved; the invite is still there.</summary>
    TryAgain,
}

/// <summary><c>SessionId</c> is the session <see cref="SessionStore.Start"/> began for a created user, for the ticket.</summary>
public sealed record InviteAccountResult(User? User, InviteOutcome Outcome, Guid? SessionId = null);

/// <summary>
/// Invites (docs/SPEC.md 4.1b): tokens, the validity check, and the one place an account is created from an invite,
/// for both the password path and the single-sign-on <c>Join</c> path, so the two cannot drift apart. It owns the
/// username check, the creator check, the failure mapping and the call to <see cref="SessionStore.Start"/> (which stores the
/// session and sets <see cref="User.LastSignedInAt"/>) in the same save.
/// Every date comes from the injected <see cref="TimeProvider"/> and is compared in memory, never in SQL.
/// Nothing here logs the token, its hash or a chosen username.
/// </summary>
public sealed class InviteService(AppDbContext db, TimeProvider time, ILogger<InviteService> logger, SettingsVersionHold hold)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    /// <summary>Invites more than this far past their expiry are removed when another invite is created or renewed.</summary>
    public static readonly TimeSpan KeepAfterExpiry = TimeSpan.FromDays(30);

    private const int TokenBytes = 32;

    /// <summary>Far longer than a real token (43 characters); anything longer is refused before it is hashed.</summary>
    private const int MaxTokenLength = 200;

    /// <summary>32 bytes from the system's cryptographic generator, as base64url. Given to the admin once.</summary>
    public static string NewToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(TokenBytes);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>The stored form of a token: upper-case hex of SHA-256. Null for a token that cannot be one.</summary>
    public static string? HashToken(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > MaxTokenLength) return null;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    /// <summary>The current time, trimmed to whole milliseconds so it compares equal after any database round trip.</summary>
    public DateTimeOffset Now()
    {
        var now = time.GetUtcNow();
        return new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
    }

    public bool IsExpired(Invite invite) => time.GetUtcNow() >= invite.ExpiresAt;

    /// <summary>The usable invite for this token, tracked, or null for every kind of bad token.</summary>
    public async Task<Invite?> FindUsableAsync(string? token, CancellationToken ct)
    {
        var hash = HashToken(token);
        if (hash is null) return null;
        return await CheckAsync(await db.Set<Invite>().SingleOrDefaultAsync(i => i.TokenHash == hash, ct), ct);
    }

    /// <summary>The usable invite with this id and token hash (as carried through a <c>Join</c> round trip), or null.</summary>
    public async Task<Invite?> FindUsableAsync(Guid id, string tokenHash, CancellationToken ct) =>
        await CheckAsync(await db.Set<Invite>().SingleOrDefaultAsync(i => i.Id == id && i.TokenHash == tokenHash, ct), ct);

    /// <summary>
    /// Not expired (in memory), and its creator still exists, is an administrator, is not disabled and is in the same term
    /// as an administrator as when the link was made or renewed (<see cref="User.InviteEpoch"/>).
    /// </summary>
    private async Task<Invite?> CheckAsync(Invite? invite, CancellationToken ct)
    {
        if (invite is null || IsExpired(invite)) return null;
        var creatorOk = await db.Set<User>().AnyAsync(u => u.Id == invite.CreatedByUserId && u.IsAdmin && !u.IsDisabled && u.InviteEpoch == invite.CreatorEpoch, ct);
        return creatorOk ? invite : null;
    }

    /// <summary>The epoch an invite made or renewed now by <paramref name="userId"/> records, read from their row; null if they are gone.</summary>
    public async Task<int?> CreatorEpochAsync(Guid userId, CancellationToken ct) =>
        await db.Set<User>().Where(u => u.Id == userId).Select(u => (int?)u.InviteEpoch).SingleOrDefaultAsync(ct);

    public Task<bool> UsernameTakenAsync(string username, CancellationToken ct)
    {
        var normalised = UsernameRules.Normalise(username);
        return db.Set<User>().AnyAsync(u => u.NormalisedUsername == normalised, ct);
    }

    /// <summary>The invite's name made into a username, with <c>-2</c>, <c>-3</c>... until free; <c>user</c> if nothing survives.</summary>
    public async Task<string> SuggestUsernameAsync(string displayName, CancellationToken ct)
    {
        var baseName = UsernameRules.Sanitise(displayName) ?? "user";
        var username = baseName;
        for (var n = 2; await UsernameTakenAsync(username, ct); n++) username = $"{baseName}-{n}";
        return username;
    }

    /// <summary>
    /// Consumes the invite and creates its user in one <c>SaveChanges</c>. In order: (for <c>Join</c>) no user may
    /// already hold the identity; the invite must still be usable; the username must be free. The tracked invite is
    /// removed with its concurrency tokens in the delete's <c>WHERE</c>, so a lost race (another accept, a renew, a
    /// cancel, or the creator being demoted) throws and rolls the insert back. <paramref name="username"/> and
    /// <paramref name="displayName"/> must already be validated.
    /// </summary>
    public async Task<InviteAccountResult> CreateAccountAsync(Guid inviteId, string tokenHash, string username, string displayName,
        string? passwordHash, OidcIdentity? identity, CancellationToken ct)
    {
        if (identity is not null && await IdentityHeldAsync(identity, ct)) return new(null, InviteOutcome.LinkInUse);

        var invite = await FindUsableAsync(inviteId, tokenHash, ct);
        if (invite is null) return new(null, InviteOutcome.InviteInvalid);
        if (await UsernameTakenAsync(username, ct)) return new(null, InviteOutcome.UsernameTaken);

        var now = time.GetUtcNow();
        var user = new User
        {
            CreatedAt = now,
            DisplayName = displayName.Trim(),
            PasswordHash = passwordHash,
            IsAdmin = invite.IsAdmin,
            OidcIssuer = identity?.Issuer,
            OidcSubject = identity?.Subject,
        };
        user.SetUsername(username);
        var sessionId = SessionStore.Start(db, user, now);
        // The invite's budgets that still exist become the new user's, each with the access the invite holds (docs/SPEC.md 4.10,
        // 4.39); a deleted budget took its row with it.
        var budgets = await BudgetGrants.OfInviteAsync(db, invite.Id, ct);
        var budgetIds = budgets.Select(b => b.BudgetId).ToList();
        db.Remove(invite);
        db.Add(user);
        db.AddRange(budgets.Select(b => new BudgetAccess { UserId = user.Id, BudgetId = b.BudgetId, CanEdit = b.CanEdit }));
        try
        {
            await hold.SaveAsync(db, ct); // conditional on the settings version when this is a join's callback
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return new(null, InviteOutcome.InviteInvalid); // the invite was consumed, renewed or cancelled meanwhile
        }
        catch (DbUpdateException ex) when (!Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(ex))
        {
            db.ChangeTracker.Clear();
            if (await UsernameTakenAsync(username, ct)) return new(null, InviteOutcome.UsernameTaken);
            if (identity is not null && await IdentityHeldAsync(identity, ct)) return new(null, InviteOutcome.LinkInUse);
            if (budgetIds.Count > 0 && await db.Set<BudgetRow>().CountAsync(b => budgetIds.Contains(b.Id), ct) != budgetIds.Count)
                return new(null, InviteOutcome.TryAgain);
            logger.LogError("Accepting an invite failed ({FailureType}).", ex.GetType().Name);
            throw;
        }
        logger.LogInformation("An invite was accepted; user {UserId} was created.", user.Id);
        return new(user, InviteOutcome.Created, sessionId);
    }

    private Task<bool> IdentityHeldAsync(OidcIdentity identity, CancellationToken ct) =>
        db.Set<User>().AnyAsync(u => u.OidcIssuer == identity.Issuer && u.OidcSubject == identity.Subject, ct);

    /// <summary>
    /// Deletes the invite. False if there is no such invite, or another request accepted, renewed or cancelled it
    /// between loading and saving (the concurrency tokens catch that), so the caller answers 404, never 500.
    /// </summary>
    public async Task<bool> CancelAsync(Guid id, CancellationToken ct)
    {
        var invite = await db.Set<Invite>().SingleOrDefaultAsync(i => i.Id == id, ct);
        if (invite is null) return false;
        db.Remove(invite);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>
    /// Saves a change that leaves <paramref name="userId"/> no longer an enabled administrator, deleting every invite
    /// and every AI assistant key (docs/SPEC.md 4.40) they made in the same save. If another request removed one of those invites first, it is dropped from the
    /// batch; if another admin renewed it (so it is now theirs), it is kept.
    /// </summary>
    public static async Task SaveRemovingInvitesOfAsync(DbContext db, Guid userId, CancellationToken ct)
    {
        db.RemoveRange(await db.Set<Invite>().Where(i => i.CreatedByUserId == userId).ToListAsync(ct));
        db.RemoveRange(await db.Set<Assistant.AssistantKey>().Where(k => k.CreatedByUserId == userId).ToListAsync(ct));
        await SaveRemovingAsync(db, made => (made is Invite invite ? invite.CreatedByUserId : ((Assistant.AssistantKey)made).CreatedByUserId) == userId, ct);
    }

    /// <summary>Marks for removal, without saving, every invite more than <see cref="KeepAfterExpiry"/> past its expiry, except <paramref name="keep"/>.</summary>
    public async Task RemoveLongExpiredAsync(Guid? keep, CancellationToken ct)
    {
        var cutoff = time.GetUtcNow() - KeepAfterExpiry;
        var all = await db.Set<Invite>().ToListAsync(ct);
        foreach (var old in all.Where(i => i.Id != keep && i.ExpiresAt < cutoff)) db.Remove(old);
    }

    /// <summary>
    /// Saves changes that delete invites (house-keeping, or a demoted administrator's invites), tolerating a deleted
    /// invite that another request removed or changed first: a gone row is dropped from the batch, and a changed one is
    /// deleted anyway only if <paramref name="stillRemove"/> says so for its current values. Any other conflict throws.
    /// </summary>
    public static Task SaveRemovingInvitesAsync(DbContext db, Func<Invite, bool> stillRemove, CancellationToken ct) =>
        SaveRemovingAsync(db, made => made is Invite invite && stillRemove(invite), ct);

    /// <summary>The same for a batch that may hold AI assistant keys as well.</summary>
    private static async Task SaveRemovingAsync(DbContext db, Func<object, bool> stillRemove, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateConcurrencyException ex) when (attempt < 5 && ex.Entries.All(e => e.Entity is Invite or Assistant.AssistantKey && e.State == EntityState.Deleted))
            {
                foreach (var entry in ex.Entries)
                {
                    var current = await entry.GetDatabaseValuesAsync(ct);
                    if (current is null || !stillRemove(current.ToObject()))
                    {
                        entry.State = EntityState.Detached;
                        continue;
                    }
                    entry.OriginalValues.SetValues(current);
                }
            }
        }
    }
}
