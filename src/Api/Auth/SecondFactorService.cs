using System.Security.Cryptography;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>What became of a code. <see cref="Unreadable"/>: the server has lost the key that protects the secret, so no app's code can be judged.</summary>
public enum CodeOutcome { Right, Wrong, TooMany, Unreadable }

/// <summary>What became of a Confirm. <see cref="StartAgain"/>: nothing being set up, or it was started too long ago or can no longer be read.</summary>
public enum ConfirmOutcome { Right, Wrong, TooMany, StartAgain, AlreadyOn }

/// <summary>
/// Two-step sign-in (docs/SPEC.md 4.45): the only reader and writer of <see cref="SecondFactor"/> and <see cref="BackupCode"/>,
/// and the one place a code is judged. The secret and the codes are never logged and never in an exception's message.
/// Methods that take a context stage changes for the caller's own save; <see cref="SpendAsync"/> saves on a scope of its own.
/// </summary>
public sealed class SecondFactorService(IServiceScopeFactory scopes, IDataProtectionProvider dataProtection, CodeThrottle throttle, TimeProvider time,
    ILoggerFactory loggers)
{
    public const string Purpose = "Budgeting.SecondFactor.v1";

    /// <summary>How long after Start its secret can still be confirmed.</summary>
    public static readonly TimeSpan SetUpWindow = TimeSpan.FromMinutes(15);

    private IDataProtector Protector => dataProtection.CreateProtector(Purpose);
    private ILogger Logger => loggers.CreateLogger(AppEvents.SignInCategory);

    /// <summary>True while the person has two-step sign-in on. One being set up is not on.</summary>
    public async Task<bool> IsOnAsync(Guid userId, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await On(scope.ServiceProvider.GetRequiredService<AppDbContext>()).AnyAsync(f => f.UserId == userId, ct);
    }

    /// <summary>The ids of everyone who has it on, for the list of people.</summary>
    public static async Task<HashSet<Guid>> WhoHasItOnAsync(AppDbContext db, CancellationToken ct) =>
        (await On(db).Select(f => f.UserId).ToListAsync(ct)).ToHashSet();

    public static Task<int> BackupCodesLeftAsync(AppDbContext db, Guid userId, CancellationToken ct) =>
        db.Set<BackupCode>().CountAsync(c => c.UserId == userId, ct);

    private static IQueryable<SecondFactor> On(AppDbContext db) => db.Set<SecondFactor>().AsNoTracking().Where(f => f.OnSince != null);

    /// <summary>
    /// Judges a code and, when it is right, spends it before answering, on a scope and save of its own: whatever the request
    /// then does, the code is dead. A clash, or a row already gone, is a wrong code, so two requests with one code never both
    /// pass. Never called inside a transaction: on sqlite it would wait for the request's own lock.
    /// </summary>
    public async Task<CodeOutcome> SpendAsync(Guid userId, string? code, CodePurpose purpose, string address, CancellationToken ct = default)
    {
        var (app, backup) = BackupCodes.Read(code);
        CodeOutcome outcome;
        if (app is not null) outcome = await SpendAppCodeAsync(userId, app, purpose, ct);
        else if (backup is not null) outcome = await SpendBackupCodeAsync(userId, backup, address, ct);
        else outcome = CodeOutcome.Wrong; // no code at all: it could never have been right, so it costs the person no try
        Log(outcome, userId, address);
        return outcome;
    }

    private async Task<CodeOutcome> SpendAppCodeAsync(Guid userId, string code, CodePurpose purpose, CancellationToken ct)
    {
        if (throttle.TryBegin(userId, purpose) is not { } place) return CodeOutcome.TooMany;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var factor = await db.Set<SecondFactor>().SingleOrDefaultAsync(f => f.UserId == userId && f.OnSince != null, ct);
            if (factor is null) return CodeOutcome.Wrong;
            if (Unprotect(factor.Secret) is not { } secret)
            {
                place.NotJudged();
                return CodeOutcome.Unreadable;
            }
            if (Totp.Accept(secret, code, time.GetUtcNow(), factor.LastStep) is not { } step) return CodeOutcome.Wrong;
            factor.LastStep = step;
            try
            {
                await db.SaveChangesAsync(CancellationToken.None); // a caller who has gone never leaves the code half spent
            }
            catch (DbUpdateConcurrencyException)
            {
                return CodeOutcome.Wrong; // another request spent a code first
            }
            place.Right();
            return CodeOutcome.Right;
        }
        catch
        {
            place.NotJudged(); // the database was busy, or the caller went away
            throw;
        }
    }

    private async Task<CodeOutcome> SpendBackupCodeAsync(Guid userId, string code, string address, CancellationToken ct)
    {
        var hash = BackupCodes.Hash(code);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!await On(db).AnyAsync(f => f.UserId == userId, ct)) return CodeOutcome.Wrong;
        if (await db.Set<BackupCode>().FirstOrDefaultAsync(c => c.UserId == userId && c.Hash == hash, ct) is not { } row) return CodeOutcome.Wrong;
        db.Remove(row);
        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateConcurrencyException)
        {
            return CodeOutcome.Wrong; // another request used it first
        }
        AppEvents.BackupCodeUsed(Logger, userId, address, await BackupCodesLeftAsync(db, userId, CancellationToken.None));
        return CodeOutcome.Right;
    }

    private void Log(CodeOutcome outcome, Guid userId, string address)
    {
        if (outcome == CodeOutcome.Wrong) AppEvents.SecondFactorWrong(Logger, userId, address);
        if (outcome == CodeOutcome.TooMany) AppEvents.SecondFactorTooMany(Logger, userId, address);
    }

    /// <summary>
    /// Stages a new secret for the person, replacing one not confirmed yet, and returns it in base 32, or null when two-step
    /// sign-in is on. One turned on after this read makes the save fail (<see cref="SecondFactor.LastStep"/>).
    /// </summary>
    public async Task<string?> StageStartAsync(AppDbContext db, Guid userId, CancellationToken ct)
    {
        var secret = Totp.NewSecret();
        var stored = Protect(secret);
        var row = await db.Set<SecondFactor>().SingleOrDefaultAsync(f => f.UserId == userId, ct);
        if (row is { OnSince: not null }) return null;
        if (row is null) db.Add(row = new SecondFactor { UserId = userId, Secret = stored });
        row.Secret = stored;
        row.StartedAt = Timestamps.ToMicroseconds(time.GetUtcNow());
        row.LastStep = 0;
        return Totp.Base32(secret);
    }

    /// <summary>
    /// Judges the first code against the secret Start gave, and when it is right stages turning it on: the moment, the code's
    /// step and ten backup codes, returned as they are shown. The caller adds the new session stamp and saves.
    /// </summary>
    public async Task<(ConfirmOutcome Outcome, IReadOnlyList<string> BackupCodes)> ConfirmAsync(AppDbContext db, Guid userId, string? code, string address, CancellationToken ct)
    {
        var row = await db.Set<SecondFactor>().SingleOrDefaultAsync(f => f.UserId == userId, ct);
        if (row is { OnSince: not null }) return (ConfirmOutcome.AlreadyOn, []);
        var now = time.GetUtcNow();
        if (row is null || now - row.StartedAt > SetUpWindow || Unprotect(row.Secret) is not { } secret) return (ConfirmOutcome.StartAgain, []);

        if (Auth.BackupCodes.Read(code).App is not { } app)
        {
            Log(CodeOutcome.Wrong, userId, address);
            return (ConfirmOutcome.Wrong, []);
        }
        if (throttle.TryBegin(userId, CodePurpose.Confirm) is not { } place)
        {
            Log(CodeOutcome.TooMany, userId, address);
            return (ConfirmOutcome.TooMany, []);
        }
        if (Totp.Accept(secret, app, now, row.LastStep) is not { } step)
        {
            Log(CodeOutcome.Wrong, userId, address);
            return (ConfirmOutcome.Wrong, []);
        }
        place.Right();
        row.OnSince = Timestamps.ToMicroseconds(now);
        row.LastStep = step;
        return (ConfirmOutcome.Right, await StageCodesAsync(db, userId, ct));
    }

    /// <summary>
    /// Stages ten new backup codes in place of every old one, or null when two-step sign-in is off. Runs in the caller's
    /// serialisable transaction, holding the person's row, so two at once never leave twenty.
    /// </summary>
    public async Task<IReadOnlyList<string>?> StageNewCodesAsync(AppDbContext db, Guid userId, CancellationToken ct)
    {
        var row = await db.Set<SecondFactor>().SingleOrDefaultAsync(f => f.UserId == userId && f.OnSince != null, ct);
        if (row is null) return null;
        db.Entry(row).Property(f => f.LastStep).IsModified = true;
        return await StageCodesAsync(db, userId, ct);
    }

    private static async Task<IReadOnlyList<string>> StageCodesAsync(AppDbContext db, Guid userId, CancellationToken ct)
    {
        db.RemoveRange(await db.Set<BackupCode>().Where(c => c.UserId == userId).ToListAsync(ct));
        var codes = Auth.BackupCodes.NewSet();
        db.AddRange(codes.Select(c => new BackupCode { UserId = userId, Hash = Auth.BackupCodes.Hash(Auth.BackupCodes.Read(c).Backup!) }));
        return codes;
    }

    /// <summary>
    /// Stages removing the person's two-step sign-in, one being set up included, with every backup code. Returns whether it was
    /// on. The caller ends the person's sessions in the same save.
    /// </summary>
    public async Task<bool> StageOffAsync(AppDbContext db, Guid userId, CancellationToken ct)
    {
        var row = await db.Set<SecondFactor>().SingleOrDefaultAsync(f => f.UserId == userId, ct);
        db.RemoveRange(await db.Set<BackupCode>().Where(c => c.UserId == userId).ToListAsync(ct));
        if (row is null) return false;
        db.Remove(row);
        return row.OnSince is not null;
    }

    private string Protect(byte[] secret) => WebEncoders.Base64UrlEncode(Protector.Protect(secret));

    /// <summary>The secret, or null when it can no longer be read (the keys were lost, or the value is damaged).</summary>
    private byte[]? Unprotect(string stored)
    {
        try
        {
            return Protector.Unprotect(WebEncoders.Base64UrlDecode(stored));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
