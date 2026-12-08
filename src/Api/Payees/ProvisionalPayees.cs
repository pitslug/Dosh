using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Payees;

/// <summary>
/// Confirming a provisional payee (docs/SPEC.md 4.12, "Provisional payees"): the flag is cleared, once and for good, when a
/// row naming the payee is approved, a person or HTTP ingest names it, or the importer lands a row on it. Only the flag changes: <see cref="Payee.Revision"/> is
/// left alone, so confirming never clashes with an entry and only with a rename, merge or delete of the payee. Changes the
/// unit of work only; the caller saves once.
/// </summary>
public static class ProvisionalPayees
{
    /// <summary>Confirms a tracked payee that is provisional; anything else is left as it is.</summary>
    public static void Confirm(Payee? payee)
    {
        if (payee is { IsProvisional: true }) payee.IsProvisional = false;
    }

    /// <summary>Confirms the provisional payees among <paramref name="payeeIds"/>, read in one query; none named costs no query.</summary>
    public static async Task ConfirmAsync(AppDbContext db, IReadOnlyCollection<Guid> payeeIds, CancellationToken ct = default)
    {
        if (payeeIds.Count == 0) return;
        var ids = payeeIds.ToList();
        foreach (var payee in await db.Set<Payee>().Where(p => p.IsProvisional && ids.Contains(p.Id)).ToListAsync(ct)) Confirm(payee);
    }
}
