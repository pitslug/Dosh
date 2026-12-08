using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Data;

/// <summary>
/// An entity whose <see cref="Revision"/> is a concurrency token (docs/SPEC.md 4.11, "Data model"). The save override
/// in <see cref="AppDbContext"/> increases it on every changed row, and EF Core sends the value the row was loaded
/// with in the update or delete, so of two writers that loaded the same row the second to save fails with a
/// <see cref="Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException"/>, answered as 409 "try again".
/// Transactions and payee rules carry one.
/// </summary>
public interface IRevisioned
{
    int Revision { get; set; }
}

public static class Revisions
{
    /// <summary>
    /// Makes the next save of <paramref name="entity"/> succeed only if the stored row is still at
    /// <paramref name="revision"/>: the revision a caller read earlier (an import plan's snapshot), not the one the
    /// row had when this context loaded it. Call after loading the row and before changing or removing it.
    /// </summary>
    public static void Hold(DbContext db, IRevisioned entity, int revision) =>
        db.Entry(entity).Property(nameof(IRevisioned.Revision)).OriginalValue = revision;

    /// <summary>
    /// Holds <paramref name="entity"/> at <paramref name="revision"/> for the next save even if nothing on it changes: the
    /// save writes the row with that revision as its condition, so a writer that changed or removed it since makes the save
    /// fail, and the write takes the row's lock. A hold that changes nothing but the revision is not a change to the row, so
    /// the revision stays where it was (<see cref="AppDbContext"/>'s save override); if the unit of work changes the row as
    /// well, it rises by one as any change does. The hold lasts for the next successful save only.
    /// </summary>
    public static void HoldUnchanged(AppDbContext db, IRevisioned entity, int revision)
    {
        Hold(db, entity, revision);
        db.Entry(entity).Property(nameof(IRevisioned.Revision)).IsModified = true;
        db.HeldUnchanged.Add(entity);
    }
}
