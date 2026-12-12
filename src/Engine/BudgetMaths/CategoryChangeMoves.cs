namespace Budgeting.Engine.BudgetMaths;

/// <summary>
/// One whole transaction as a write found it and as it leaves it: every entry of it (an unsplit row or its lines, both legs of
/// a transfer). An empty list is a transaction that did not exist.
/// </summary>
public sealed record ChangedTransaction(IReadOnlyList<LedgerEntry> Before, IReadOnlyList<LedgerEntry> After);

/// <summary>A change to one leaf category's allocation in one month.</summary>
public sealed record AllocationShift(YearMonth Month, Guid CategoryId, Money Change);

/// <summary>
/// What a category change moves of past months' allocations: the <see cref="Shifts"/> kept, and the past months whose moves were
/// <see cref="LeftOut"/> because the calculation showed they would change a figure. Both in month order.
/// </summary>
public sealed record MovesPlan(IReadOnlyList<AllocationShift> Shifts, IReadOnlyList<YearMonth> LeftOut);

/// <summary>
/// Past months' allocations following a category change (owner, 5 December 2026; spec 2.4 "Moving the allocations too").
/// <para>
/// Proposal: for every month before <c>thisMonth</c>, each changed transaction whose only change in that month is which categories,
/// or income, its money sits on proposes an allocation equal to the spending moved, per category: the old category's allocation
/// changes by the money that left it and the new one's by the money that reached it, with opposite signs. Only the same row
/// counts: in that month its entries keep their accounts and their amount per account, the total on categories and income is the
/// same, and its Uncategorised and payment effects are unchanged. Income has no allocation, so a change between a category and
/// income proposes only the category's side.
/// </para>
/// <para>
/// Verification: a month's proposal is kept only when the calculation proves it neutral. With the months kept so far and this one,
/// every month's Unallocated and every category's Available (payment categories and the Uncategorised bucket included), over the
/// whole run, must be exactly what they are with those months' proposing rows left as they were and nothing moved. Months are
/// tried oldest first; a month that would change any figure is left out (its rows still change, with nothing moved). The engine
/// is non-linear where card spending meets an overspent category (how overspending splits between cash and the card, and what
/// reaches the card's payment category), so neutrality is proven, never predicted. Pure.
/// </para>
/// </summary>
/// <summary>
/// What a category change proposes to move, before verification (<see cref="CategoryChangeMoves.Propose"/>): made from the accounts
/// and categories alone.
/// </summary>
public sealed class MovesProposal
{
    internal MovesProposal(IReadOnlyList<ChangedTransaction> changes, SortedDictionary<YearMonth, Dictionary<Guid, Money>> shifts, HashSet<(int, YearMonth)> proposing) =>
        (Changes, Shifts, Proposing) = (changes, shifts, proposing);

    internal IReadOnlyList<ChangedTransaction> Changes { get; }
    internal SortedDictionary<YearMonth, Dictionary<Guid, Money>> Shifts { get; }
    internal HashSet<(int Change, YearMonth Month)> Proposing { get; }

    /// <summary>Nothing is proposed: no past month moves, and the budget need not be read.</summary>
    public bool IsEmpty => Shifts.Count == 0;

    /// <summary>
    /// Every proposed allocation change, in month order, before verification: what a caller checks against its own refusals (a
    /// category holding line items, an amount beyond the largest) to choose the months it excludes from
    /// <see cref="CategoryChangeMoves.Verify(MovesProposal, BudgetInputs, IReadOnlySet{YearMonth})"/>.
    /// </summary>
    public IReadOnlyList<AllocationShift> Proposed =>
        Shifts.SelectMany(m => m.Value.OrderBy(x => x.Key).Select(x => new AllocationShift(m.Key, x.Key, x.Value))).ToList();

    /// <summary>
    /// This proposal without the months given: nothing is moved or verified for them, and their rows count as changed (never
    /// reverted), as a month left out does.
    /// </summary>
    internal MovesProposal Without(IReadOnlySet<YearMonth> months) => months.Count == 0 ? this
        : new MovesProposal(Changes, new SortedDictionary<YearMonth, Dictionary<Guid, Money>>(Shifts.Where(m => !months.Contains(m.Key)).ToDictionary(m => m.Key, m => m.Value)),
            Proposing.Where(p => !months.Contains(p.Month)).ToHashSet());
}

public static class CategoryChangeMoves
{
    /// <param name="untouched">Accounts, categories, allocations as stored, and every entry the write leaves alone.</param>
    /// <param name="changes">Every whole transaction the write changed, before and after.</param>
    /// <param name="thisMonth">Today's month: only months before it move.</param>
    /// <exception cref="ArgumentException">An entry names an account or category not given, or is invalid, as for <see cref="BudgetCalculator.Calculate"/>.</exception>
    public static MovesPlan Plan(BudgetInputs untouched, IReadOnlyList<ChangedTransaction> changes, YearMonth thisMonth) =>
        Plan(untouched, changes, thisMonth, out _);

    /// <summary><see cref="Plan(BudgetInputs, IReadOnlyList{ChangedTransaction}, YearMonth)"/>, reporting how many calculations it ran.</summary>
    internal static MovesPlan Plan(BudgetInputs untouched, IReadOnlyList<ChangedTransaction> changes, YearMonth thisMonth, out int calculations) =>
        Verify(Propose(untouched.Accounts, untouched.Categories, changes, thisMonth), untouched, out calculations);

    /// <summary>
    /// The proposal alone, from the accounts and categories only: no allocation or untouched entry is read, so a caller can skip
    /// reading the whole budget when nothing is proposed (<see cref="MovesProposal.IsEmpty"/>).
    /// </summary>
    /// <exception cref="ArgumentException">An entry names an account or category not given, or is invalid.</exception>
    public static MovesProposal Propose(IReadOnlyList<Account> accounts, IReadOnlyList<Category> categories, IReadOnlyList<ChangedTransaction> changes, YearMonth thisMonth)
    {
        if (thisMonth == default) throw new ArgumentException("No month given.", nameof(thisMonth));
        var model = BudgetModel.Create(new BudgetInputs(accounts, categories, [], changes.SelectMany(c => c.Before.Concat(c.After)).ToList()));
        var shifts = new SortedDictionary<YearMonth, Dictionary<Guid, Money>>();
        var proposing = new HashSet<(int Change, YearMonth Month)>();
        for (var i = 0; i < changes.Count; i++)
        {
            var before = EffectsByMonth(changes[i].Before, model, thisMonth);
            var after = EffectsByMonth(changes[i].After, model, thisMonth);
            foreach (var month in before.Keys.Union(after.Keys))
            {
                var b = before.GetValueOrDefault(month) ?? new MonthEffects();
                var a = after.GetValueOrDefault(month) ?? new MonthEffects();
                if (!b.SameRowWithOnlyCategoriesChanged(a)) continue;
                var any = false;
                foreach (var category in b.Categories.Keys.Union(a.Categories.Keys))
                {
                    var shift = b.Categories.GetValueOrDefault(category) - a.Categories.GetValueOrDefault(category);
                    if (shift.IsZero) continue;
                    if (!shifts.TryGetValue(month, out var byCategory)) shifts[month] = byCategory = new Dictionary<Guid, Money>();
                    byCategory[category] = byCategory.GetValueOrDefault(category) + shift;
                    any = true;
                }
                if (any) proposing.Add((i, month));
            }
        }
        foreach (var month in shifts.Keys.ToList())
        {
            foreach (var zero in shifts[month].Where(x => x.Value.IsZero).Select(x => x.Key).ToList()) shifts[month].Remove(zero);
            if (shifts[month].Count == 0) shifts.Remove(month);
        }
        return new MovesProposal(changes, shifts, proposing);
    }

    /// <summary>The verification of <paramref name="proposal"/> against the budget as stored (see the class summary).</summary>
    public static MovesPlan Verify(MovesProposal proposal, BudgetInputs untouched) => Verify(proposal, untouched, out int _);

    /// <summary>
    /// The verification of <paramref name="proposal"/> without the <paramref name="excluded"/> months (ones whose moves the caller
    /// refuses): those months are neither moved, nor tried with the others, nor listed as left out; their rows count as changed,
    /// so every month kept is proven with them changed and nothing moved. The caller reports them.
    /// </summary>
    public static MovesPlan Verify(MovesProposal proposal, BudgetInputs untouched, IReadOnlySet<YearMonth> excluded) =>
        Verify(proposal.Without(excluded), untouched, out int _);

    /// <summary>The verification, reporting how many whole calculations it ran.</summary>
    internal static MovesPlan Verify(MovesProposal proposal, BudgetInputs untouched, out int calculations)
    {
        var plan = Verify(proposal, untouched, out VerifyCost cost);
        calculations = cost.Calculations;
        return plan;
    }

    /// <summary>
    /// What a verification cost: whole calculations (every month, every category), months worked out for every category (inside
    /// those and by the one-at-a-time trials), months tried one at a time, and trials the one-at-a-time figures left to whole
    /// calculations.
    /// </summary>
    internal sealed record VerifyCost(int Calculations, int Months, int Trials, int WholeTrials);

    /// <summary>
    /// The verification, reporting what it cost. Every proposed month is tried together first: when that passes, all are kept
    /// after two calculations. Only when it fails are months tried one at a time, oldest first, each with the months kept so far,
    /// worked out month by month in one pass (<see cref="BudgetCalculator.MoveTrials"/>): the trials cost about one calculation
    /// between them however many months there are, with exactly the answers two whole calculations per trial give. When an entry
    /// shares a transfer pair id with an entry of another month (only in hand-made data), one entry's effect can depend on another
    /// month's, which the trials do not allow for, and each trial is two whole calculations instead. The untouched entries are
    /// classified once for every trial (<see cref="BudgetCalculator.Partial"/>).
    /// </summary>
    internal static MovesPlan Verify(MovesProposal proposal, BudgetInputs untouched, out VerifyCost cost)
    {
        cost = new VerifyCost(0, 0, 0, 0);
        if (proposal.IsEmpty) return new MovesPlan([], []);
        var shifts = proposal.Shifts;
        var partial = new BudgetCalculator.Partial(untouched, proposal.Changes.SelectMany(c => c.Before.Concat(c.After)));
        var all = shifts.Keys.ToList();
        List<YearMonth> kept = [], leftOut = [];
        var calculations = 0;
        var months = 0;
        if (all.Count > 1 && Neutral(partial, proposal, all.ToHashSet(), ref calculations, ref months)) kept = all;
        else if (PairsStayInTheirMonth(proposal, untouched))
        {
            var trials = new BudgetCalculator.MoveTrials(
                partial.With(Entries(proposal, reverted: new HashSet<YearMonth>()), []),
                partial.With(Entries(proposal, reverted: all.ToHashSet()), []),
                shifts);
            foreach (var month in all)
            {
                if (trials.TryKeep(month, () => Neutral(partial, proposal, kept.Append(month).ToHashSet(), ref calculations, ref months))) kept.Add(month);
                else leftOut.Add(month);
            }
            cost = new VerifyCost(calculations, months + trials.MonthsWorked, all.Count, trials.WholeTrials);
        }
        else
        {
            foreach (var month in all)
            {
                if (Neutral(partial, proposal, kept.Append(month).ToHashSet(), ref calculations, ref months)) kept.Add(month);
                else leftOut.Add(month);
            }
            cost = new VerifyCost(calculations, months, all.Count, 0);
        }
        if (cost.Calculations == 0 && cost.Trials == 0) cost = new VerifyCost(calculations, months, 0, 0);
        return new MovesPlan(
            kept.SelectMany(m => shifts[m].OrderBy(x => x.Key).Select(x => new AllocationShift(m, x.Key, x.Value))).ToList(),
            leftOut);
    }

    /// <summary>
    /// Whether every entry carrying a transfer pair id that a changed entry carries is dated in one month: then each entry's effect
    /// depends only on entries of its own month (a lone leg is judged on the entries sharing its pair id), as the trials need.
    /// </summary>
    private static bool PairsStayInTheirMonth(MovesProposal proposal, BudgetInputs untouched)
    {
        var changed = proposal.Changes.SelectMany(c => c.Before.Concat(c.After)).ToList();
        var pairs = changed.Select(e => e.TransferPairId).OfType<Guid>().ToHashSet();
        if (pairs.Count == 0) return true;
        var monthOf = new Dictionary<Guid, YearMonth>();
        foreach (var e in changed.Concat(untouched.Entries))
        {
            if (e.TransferPairId is not Guid pair || !pairs.Contains(pair)) continue;
            var month = YearMonth.From(e.Date);
            if (monthOf.TryGetValue(pair, out var known) && known != month) return false;
            monthOf[pair] = month;
        }
        return true;
    }

    /// <summary>
    /// Whether moving the allocations of <paramref name="months"/> together with every change made gives exactly the figures of
    /// every change made except those months' proposing rows, with nothing moved. Two calculations.
    /// </summary>
    private static bool Neutral(BudgetCalculator.Partial partial, MovesProposal proposal, HashSet<YearMonth> months, ref int calculations, ref int monthsWorked)
    {
        var moved = partial.With(Entries(proposal, reverted: new HashSet<YearMonth>()),
            months.SelectMany(m => proposal.Shifts[m].Select(x => new Allocation(m, x.Key, x.Value))).ToList());
        var asIfUnchanged = partial.With(Entries(proposal, reverted: months), []);
        var firsts = new[] { moved.DataMonths.First, asIfUnchanged.DataMonths.First }.OfType<YearMonth>().ToList();
        if (firsts.Count == 0) return true;
        var lasts = new[] { moved.DataMonths.Last, asIfUnchanged.DataMonths.Last }.OfType<YearMonth>().ToList();
        var (from, to) = (firsts.Min(), lasts.Max());
        calculations += 2;
        var same = SameFigures(moved.Calculate(from, to), asIfUnchanged.Calculate(from, to));
        monthsWorked += moved.MonthsWorked + asIfUnchanged.MonthsWorked;
        return same;
    }

    /// <summary>
    /// Each changed transaction as it leaves its entries, except that in a month of <paramref name="reverted"/> a transaction
    /// proposing a move there keeps its entries of that month as they were.
    /// </summary>
    private static List<LedgerEntry> Entries(MovesProposal proposal, IReadOnlySet<YearMonth> reverted)
    {
        var entries = new List<LedgerEntry>();
        for (var i = 0; i < proposal.Changes.Count; i++)
        {
            bool Reverted(LedgerEntry e) => reverted.Contains(YearMonth.From(e.Date)) && proposal.Proposing.Contains((i, YearMonth.From(e.Date)));
            entries.AddRange(proposal.Changes[i].After.Where(e => !Reverted(e)));
            entries.AddRange(proposal.Changes[i].Before.Where(Reverted));
        }
        return entries;
    }

    /// <summary>
    /// Whether two calculations over the same months have the same Unallocated in every month and the same Available for every
    /// category, stopping at the first difference. Months that share one list of rows in both are compared once.
    /// </summary>
    private static bool SameFigures(BudgetResult a, BudgetResult b)
    {
        if (a.Months.Count != b.Months.Count) return false;
        IReadOnlyList<CategoryMonth>? lastA = null, lastB = null;
        using var other = b.Months.GetEnumerator();
        foreach (var x in a.Months)
        {
            other.MoveNext();
            var y = other.Current;
            if (x.Month != y.Month || x.Unallocated != y.Unallocated) return false;
            if (ReferenceEquals(x.Categories, lastA) && ReferenceEquals(y.Categories, lastB)) continue;
            if (x.Categories.Count != y.Categories.Count) return false;
            for (var i = 0; i < x.Categories.Count; i++)
                if (x.Categories[i].CategoryId != y.Categories[i].CategoryId || x.Categories[i].Available != y.Categories[i].Available) return false;
            (lastA, lastB) = (x.Categories, y.Categories);
        }
        return true;
    }

    /// <summary>The effects of one transaction's entries in each month before <paramref name="thisMonth"/>.</summary>
    private static Dictionary<YearMonth, MonthEffects> EffectsByMonth(IReadOnlyList<LedgerEntry> entries, BudgetModel model, YearMonth thisMonth)
    {
        var byMonth = new Dictionary<YearMonth, MonthEffects>();
        var lone = TransferPairs.LoneFlags(entries);
        for (var i = 0; i < entries.Count; i++)
        {
            var month = YearMonth.From(entries[i].Date);
            if (month >= thisMonth) continue;
            var effect = EntryEffects.Classify(entries[i], model, lone[i]);
            if (!byMonth.TryGetValue(month, out var sums)) byMonth[month] = sums = new MonthEffects();
            sums.Add(entries[i], effect);
        }
        return byMonth;
    }

    /// <summary>One transaction's entries and effects in one month.</summary>
    private sealed class MonthEffects
    {
        /// <summary>Cash and credit activity on real categories (never the Uncategorised bucket).</summary>
        public Dictionary<Guid, Money> Categories { get; } = new();
        private Dictionary<Guid, Money> Payments { get; } = new();
        /// <summary>The amount per account and transfer account: the same row keeps them.</summary>
        private Dictionary<(Guid Account, Guid? Transfer), Money> Accounts { get; } = new();
        private Money Income { get; set; }
        private Money Uncategorised { get; set; }

        public void Add(LedgerEntry entry, EntryEffect effect)
        {
            var key = (entry.AccountId, entry.TransferAccountId);
            Accounts[key] = Accounts.GetValueOrDefault(key) + entry.Amount;
            switch (effect.Kind)
            {
                case EffectKind.Income:
                    Income += effect.Amount;
                    break;
                case EffectKind.CashActivity or EffectKind.CreditActivity when effect.CategoryId == BudgetCalculator.UncategorisedId:
                    Uncategorised += effect.Amount;
                    break;
                case EffectKind.CashActivity or EffectKind.CreditActivity:
                    Categories[effect.CategoryId] = Categories.GetValueOrDefault(effect.CategoryId) + effect.Amount;
                    break;
                case EffectKind.PaymentActivity:
                    Payments[effect.CategoryId] = Payments.GetValueOrDefault(effect.CategoryId) + effect.Amount;
                    break;
            }
        }

        private Money CategorisedTotal => Categories.Values.Aggregate(Income, (sum, m) => sum + m);

        /// <summary>
        /// Whether this is the same row with only its categories (or income) changed: the same amount on each account, the same
        /// total on categories and income, and the same Uncategorised and payment effects.
        /// </summary>
        public bool SameRowWithOnlyCategoriesChanged(MonthEffects other) =>
            SameNonZero(Accounts, other.Accounts)
            && Uncategorised == other.Uncategorised
            && CategorisedTotal == other.CategorisedTotal
            && SameNonZero(Payments, other.Payments);

        private static bool SameNonZero<TKey>(Dictionary<TKey, Money> a, Dictionary<TKey, Money> b) where TKey : notnull =>
            a.Where(x => !x.Value.IsZero).OrderBy(x => x.Key.ToString(), StringComparer.Ordinal)
                .SequenceEqual(b.Where(x => !x.Value.IsZero).OrderBy(x => x.Key.ToString(), StringComparer.Ordinal));
    }
}
