using Budgeting.Engine;
using E = Budgeting.Engine.BudgetMaths;

namespace Budgeting.Api.Transactions;

/// <summary>
/// Stored transactions as the budget engine reads them, and the engine's one rule for a lone transfer leg
/// (<see cref="E.TransferPairs"/>; owner, 5 December 2026) asked of stored rows, so the server and the engine never disagree
/// about which leg is lone. A lone leg is, to every budget and category rule, the plain row it is in the budget.
/// </summary>
public static class TransferLegs
{
    /// <summary>A stored row (not a split parent) as the engine's ledger entry.</summary>
    public static E.LedgerEntry EntryOf(Transaction t) =>
        new(t.Date, t.AccountId, Money.FromCents(t.AmountCents), t.CategoryId, t.TransferAccountId, t.IsIncome, t.IsStartingBalance, t.TransferPairId);

    /// <summary>
    /// Whether a stored top-level row is a lone transfer leg (<see cref="E.TransferPairs.IsLone"/>), given the stored rows that
    /// share its <c>TransferPairId</c>; the row itself and split lines among them are ignored. Never true for a row that is not
    /// a transfer leg.
    /// </summary>
    public static bool IsLone(Transaction row, IEnumerable<Transaction> sharingItsPairId) =>
        E.TransferPairs.IsLone(EntryOf(row), Others(row, sharingItsPairId).Select(EntryOf));

    /// <summary>
    /// A transfer leg's other leg: the one row sharing its pair id that is its pair, or null when the row is lone or is not a
    /// transfer leg. A row sharing its pair id that does not mirror it is never its other leg: it is a lone leg of its own.
    /// </summary>
    public static Transaction? PartnerOf(Transaction row, IEnumerable<Transaction> sharingItsPairId)
    {
        if (row.TransferAccountId is null || row.TransferPairId is not Guid pair) return null;
        var sharing = Others(row, sharingItsPairId).Where(t => t.TransferPairId == pair).Take(2).ToList();
        return sharing.Count == 1 && E.TransferPairs.ArePair(EntryOf(row), EntryOf(sharing[0])) ? sharing[0] : null;
    }

    private static IEnumerable<Transaction> Others(Transaction row, IEnumerable<Transaction> rows) =>
        rows.Where(t => !ReferenceEquals(t, row) && t.Id != row.Id && t.SplitParentId is null);
}
