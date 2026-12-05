namespace Budgeting.Engine.BudgetMaths;

/// <summary>
/// The one rule for a lone transfer leg (owner, 5 December 2026; spec 2.4), shared by the budget calculation and the server.
/// A transfer leg's pair is the one other entry carrying its <see cref="LedgerEntry.TransferPairId"/>, when that entry sits
/// on the leg's other account, transfers back to the leg's account, on the same date, for the opposite amount: the two legs a
/// transfer is always written as. A transfer leg with no pair (no pair id, no other entry carrying it, several, or one that
/// does not mirror it) is lone, and a lone leg has exactly the effect of the same entry as a plain row (<see cref="AsPlainRow"/>).
/// </summary>
public static class TransferPairs
{
    /// <summary>Whether <paramref name="other"/> is <paramref name="leg"/>'s pair, judged on the two entries alone.</summary>
    public static bool ArePair(LedgerEntry leg, LedgerEntry other) =>
        leg.TransferPairId is Guid pair && other.TransferPairId == pair
        && leg.TransferAccountId is Guid otherAccount && other.AccountId == otherAccount && other.TransferAccountId == leg.AccountId
        && other.Date == leg.Date && other.Amount.Cents == checked(-leg.Amount.Cents);

    /// <summary>
    /// Whether a transfer leg is lone, given the other entries that carry its pair id (<paramref name="sharingItsPairId"/>,
    /// without the leg itself; any entry with another pair id is ignored). Never true for an entry that is not a transfer leg.
    /// </summary>
    public static bool IsLone(LedgerEntry leg, IEnumerable<LedgerEntry> sharingItsPairId)
    {
        if (leg.TransferAccountId is null) return false;
        if (leg.TransferPairId is not Guid pair) return true;
        var sharing = sharingItsPairId.Where(e => e.TransferPairId == pair).Take(2).ToList();
        return !(sharing.Count == 1 && ArePair(leg, sharing[0]));
    }

    /// <summary>
    /// Which of these entries are lone transfer legs, by index: the same answer as <see cref="IsLone"/> asked of each entry with
    /// every other entry carrying its pair id. Pure and independent of order.
    /// </summary>
    internal static bool[] LoneFlags(IReadOnlyList<LedgerEntry> entries)
    {
        var byPair = new Dictionary<Guid, List<int>>();
        for (var i = 0; i < entries.Count; i++)
            if (entries[i].TransferPairId is Guid pair)
            {
                if (!byPair.TryGetValue(pair, out var list)) byPair[pair] = list = [];
                list.Add(i);
            }
        var lone = new bool[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.TransferAccountId is null) continue;
            lone[i] = entry.TransferPairId is not Guid pair
                || byPair[pair] is not { Count: 2 } legs
                || !ArePair(entry, entries[legs[0] == i ? legs[1] : legs[0]]);
        }
        return lone;
    }

    /// <summary>The entry as a plain row: its transfer fields dropped. A lone leg's effect is this entry's effect.</summary>
    public static LedgerEntry AsPlainRow(LedgerEntry leg) => leg with { TransferAccountId = null, TransferPairId = null };
}
