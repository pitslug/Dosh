using System.Globalization;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>The settings version moved on after the single-sign-on callback checked it: the round trip is refused.</summary>
public sealed class SettingsChangedDuringCallbackException(Exception? inner = null)
    : Exception("The sign-in settings changed during a single-sign-on callback.", inner);

/// <summary>
/// Makes the single-sign-on callback's own save conditional on the settings version it checked (docs/SPEC.md 4.1d), so a
/// settings save can never commit between the check and the save and leave a round trip completed under the old settings.
/// One per request. The callback calls <see cref="Expect"/> after its check; every save the callback's services make then
/// goes through <see cref="SaveAsync"/>, which writes the version row unchanged in the same save with the version read in
/// its <c>WHERE</c> (<see cref="Setting.Value"/> is a concurrency token); the row always exists (<see cref="EnsureRowAsync"/>). A
/// settings save claims the next version with a conditional update of that same row, so of the two only one can win.
/// With nothing expected (every other request) it is a plain save.
/// </summary>
public sealed class SettingsVersionHold
{
    private int? _expected;

    public void Expect(int version) => _expected = version;

    /// <summary>
    /// Saves <paramref name="db"/>. When a version is expected and the stored one has moved, throws
    /// <see cref="SettingsChangedDuringCallbackException"/> with nothing saved; any other failure is rethrown as it was.
    /// Inside an open transaction the stored version is not read again after a failure (Postgres has aborted the
    /// transaction): the caller rolls back and asks <see cref="MovedAsync"/>.
    /// </summary>
    public async Task<int> SaveAsync(DbContext db, CancellationToken ct)
    {
        if (_expected is not { } expected) return await db.SaveChangesAsync(ct);
        await TouchAsync(db, expected, ct);
        try
        {
            return await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException failure) when (db.Database.CurrentTransaction is null)
        {
            if (!await MovedAsync(db, ct)) throw;
            db.ChangeTracker.Clear();
            throw new SettingsChangedDuringCallbackException(failure);
        }
    }

    /// <summary>True when a version is expected and the stored one is no longer it. Read with no tracking.</summary>
    public async Task<bool> MovedAsync(DbContext db, CancellationToken ct) =>
        _expected is { } expected && await StoredAsync(db, ct) != expected;

    private static async Task TouchAsync(DbContext db, int expected, CancellationToken ct)
    {
        var text = expected.ToString(CultureInfo.InvariantCulture);
        var row = db.ChangeTracker.Entries<Setting>().Select(e => e.Entity).SingleOrDefault(s => s.Key == AuthSettingKeys.SettingsVersion)
            ?? await db.Set<Setting>().SingleOrDefaultAsync(s => s.Key == AuthSettingKeys.SettingsVersion, ct);
        // The row always exists (the migration and start-up seed it; nothing deletes it). Without it there is nothing to
        // hold the save to, so the round trip is refused rather than completed unheld.
        if (row is null) throw new SettingsChangedDuringCallbackException();
        var entry = db.Entry(row);
        entry.Property(s => s.Value).OriginalValue = text;
        entry.Property(s => s.Value).IsModified = true; // rewritten unchanged, so the version read is in the WHERE
    }

    /// <summary>
    /// Seeds the settings version row at version 0 when it is missing (a database built from the model, or one that
    /// predates the migration that seeds it), so every later write to it is one conditional update. Idempotent; run at
    /// start-up before any request.
    /// </summary>
    public static async Task EnsureRowAsync(DbContext db, CancellationToken ct)
    {
        if (await db.Set<Setting>().AnyAsync(s => s.Key == AuthSettingKeys.SettingsVersion, ct)) return;
        db.Add(new Setting { Key = AuthSettingKeys.SettingsVersion, Value = "0" });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            // Another start-up on the same database seeded it first; anything else is a real fault.
            if (!await db.Set<Setting>().AsNoTracking().AnyAsync(s => s.Key == AuthSettingKeys.SettingsVersion, ct)) throw;
        }
    }

    private static async Task<int> StoredAsync(DbContext db, CancellationToken ct)
    {
        var value = await db.Set<Setting>().AsNoTracking().Where(s => s.Key == AuthSettingKeys.SettingsVersion).Select(s => s.Value).SingleOrDefaultAsync(ct);
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : 0;
    }
}
