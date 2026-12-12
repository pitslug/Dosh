using Budgeting.Engine.BudgetMaths;
using static Budgeting.Engine.Tests.BudgetMaths.Scenario;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>
/// Moving allocations with a category change tries months one at a time only when they fail together (spec 2.4, "Moving the
/// allocations too"), and those trials are worked out from one whole calculation instead of two per month. The months kept and
/// left out must be exactly what two whole calculations per trial give: every plan is compared with <see cref="MovesReference"/>
/// on invented budgets with cash and card spending, overspending, refunds, card payments, splits, income switches, transfers
/// with a category, a far-future month and months the caller excludes.
/// </summary>
public class CategoryChangeTrialTests
{
    private static readonly Guid[] Spending = [Groceries, Fuel, Power];
    private static readonly Guid[] Allocatable = [Groceries, Fuel, Power, CardAPayment, CardBPayment];

    /// <summary>A budget of <paramref name="months"/> months from November 2026, the last being this month, and changes to its past rows.</summary>
    internal static (Scenario Budget, ChangedTransaction[] Changes, YearMonth ThisMonth) Make(int seed, int months, bool far = false)
    {
        var random = new Random(seed);
        var s = new Scenario().StartingBalance(Cash, Nov1, 100 + random.Next(1_500));
        DateOnly Day(YearMonth m) => new(m.Year, m.Month, 1 + random.Next(28));
        Guid Pick(Guid[] from) => from[random.Next(from.Length)];
        var thisMonth = Nov.AddMonths(months - 1);
        var tracked = new List<List<LedgerEntry>>(); // transfers with a category, by their legs
        for (var i = 0; i < months; i++)
        {
            var m = Nov.AddMonths(i);
            if (random.Next(3) > 0) s.Income(Cash, Day(m), random.Next(1_200));
            for (var k = random.Next(4); k > 0; k--) s.Allocate(m, Pick(Allocatable), random.Next(-150, 400));
            for (var k = random.Next(5); k > 0; k--)
                s.Spend(random.Next(5) switch { 0 => CardA, 1 => CardB, _ => Cash }, Day(m), 1 + random.Next(300), random.Next(9) == 0 ? null : Pick(Spending));
            if (random.Next(3) == 0) s.Refund(random.Next(2) == 0 ? CardA : Cash, Day(m), 1 + random.Next(60), Pick(Spending));
            if (random.Next(3) == 0) s.Transfer(Cash, random.Next(2) == 0 ? CardA : CardB, Day(m), 1 + random.Next(250));
            if (random.Next(6) == 0)
            {
                var before = s.Entries.Count;
                s.Transfer(Cash, House, Day(m), 1 + random.Next(120), Pick(Spending));
                tracked.Add(s.Entries.Skip(before).ToList());
            }
        }
        if (far) s.Allocate(new YearMonth(2206, 3), Pick(Allocatable), 1 + random.Next(100));

        var changes = new List<ChangedTransaction>();
        foreach (var e in s.Entries.ToList())
        {
            if (e.IsStartingBalance || e.TransferAccountId is not null || YearMonth.From(e.Date) >= thisMonth || random.Next(3) != 0) continue;
            var onCash = e.AccountId == Cash;
            List<LedgerEntry> after = random.Next(6) switch
            {
                0 when onCash && !e.IsIncome && e.CategoryId is not null => [e with { CategoryId = null, IsIncome = true }],
                0 or 1 when onCash && e.IsIncome => [e with { IsIncome = false, CategoryId = Pick(Spending) }],
                2 when !e.IsIncome && Math.Abs(e.Amount.Cents) > 1 => Split(e, random.Next(1, (int)Math.Min(Math.Abs(e.Amount.Cents), int.MaxValue)), Pick(Spending), Pick(Spending)),
                _ when !e.IsIncome => [e with { CategoryId = Pick(Spending) }],
                _ => [e],
            };
            changes.Add(new ChangedTransaction([e], after));
        }
        foreach (var legs in tracked.Where(l => YearMonth.From(l[0].Date) < thisMonth && random.Next(2) == 0))
        {
            var to = Pick(Spending);
            changes.Add(new ChangedTransaction(legs, legs.Select(l => l with { CategoryId = to }).ToList()));
        }
        return (s, changes.ToArray(), thisMonth);
    }

    private static List<LedgerEntry> Split(LedgerEntry e, long part, Guid one, Guid other)
    {
        var sign = e.Amount.IsNegative ? -1 : 1;
        return [e with { Amount = Money.FromCents(sign * part), CategoryId = one }, e with { Amount = Money.FromCents(e.Amount.Cents - sign * part), CategoryId = other }];
    }

    internal static BudgetInputs Untouched(Scenario s, IEnumerable<ChangedTransaction> changes)
    {
        var entries = s.Entries.ToList();
        foreach (var e in changes.SelectMany(c => c.Before)) entries.Remove(e);
        return new BudgetInputs(s.Accounts, s.Categories, s.Allocations, entries);
    }

    [Fact]
    public void Every_plan_keeps_and_leaves_out_exactly_the_months_two_whole_calculations_per_trial_do()
    {
        int oneAtATime = 0, withLeftOut = 0, mixed = 0, cases = 0;
        for (var seed = 1; seed <= 400; seed++)
        {
            var (s, changes, thisMonth) = Make(seed, months: 3 + seed % 12, far: seed % 5 == 0);
            if (changes.Length == 0) continue;
            var untouched = Untouched(s, changes);
            var proposal = CategoryChangeMoves.Propose(s.Accounts, s.Categories, changes, thisMonth);
            var random = new Random(seed);
            var excluded = seed % 4 == 0 ? proposal.Proposed.Select(p => p.Month).Distinct().Where(_ => random.Next(3) == 0).ToHashSet() : new HashSet<YearMonth>();

            var expected = MovesReference.Verify(proposal, untouched, excluded);
            var plan = CategoryChangeMoves.Verify(proposal.Without(excluded), untouched, out CategoryChangeMoves.VerifyCost cost);

            Assert.True(expected.LeftOut.SequenceEqual(plan.LeftOut), $"Seed {seed}: left out {string.Join(",", plan.LeftOut)}, expected {string.Join(",", expected.LeftOut)}");
            Assert.True(expected.Shifts.SequenceEqual(plan.Shifts), $"Seed {seed}: kept moves differ");
            cases++;
            if (cost.Trials > 0) oneAtATime++;
            if (plan.LeftOut.Count > 0) withLeftOut++;
            if (plan.LeftOut.Count > 0 && plan.Shifts.Count > 0 && cost.Trials > 0) mixed++;
        }
        // The shapes reach every path: months tried one at a time, months left out, and both kept and left out in one plan.
        Assert.True(oneAtATime >= 200 && withLeftOut >= 150 && mixed >= 120, $"{cases} cases: {oneAtATime} one at a time, {withLeftOut} with a month left out, {mixed} mixed");
    }

    /// <summary>
    /// A proposal made by hand, not by <see cref="CategoryChangeMoves.Propose"/>: changes that may also delete a row, change its
    /// amount, account or month, each proposing the category money it moves in each past month. Such a change can leave every
    /// Available as it was while moving money held (a deleted row's allocation taken back), so the trials' comparison of
    /// Unallocated decides.
    /// </summary>
    private static MovesProposal ByHand(int seed, Scenario s, ChangedTransaction[] proposed, YearMonth thisMonth, out ChangedTransaction[] changes)
    {
        var random = new Random(seed * 7919);
        changes = proposed.Select(c => random.Next(4) switch
        {
            0 => c with { After = [] },
            1 => c with { After = c.After.Select(e => e with { Amount = Money.FromCents(e.Amount.Cents / 2) }).ToList() },
            2 when c.After.All(e => e.AccountId == Cash) => c with { After = c.After.Select(e => e with { AccountId = Savings }).ToList() },
            3 when c.After.All(e => e.TransferAccountId is null) => c with { After = c.After.Select(e => e with { Date = e.Date.AddMonths(random.Next(-1, 2)) }).ToList() },
            _ => c,
        }).ToArray();
        var shifts = new SortedDictionary<YearMonth, Dictionary<Guid, Money>>();
        var proposing = new HashSet<(int, YearMonth)>();
        for (var i = 0; i < changes.Length; i++)
        {
            // Category money per month: a transfer's sits on its cash leg only.
            void Add(IEnumerable<LedgerEntry> entries, int sign)
            {
                foreach (var e in entries.Where(e => e.CategoryId is not null && (e.TransferAccountId is null || e.AccountId == Cash) && YearMonth.From(e.Date) < thisMonth))
                {
                    var month = YearMonth.From(e.Date);
                    if (!shifts.TryGetValue(month, out var byCategory)) shifts[month] = byCategory = new Dictionary<Guid, Money>();
                    byCategory[e.CategoryId!.Value] = byCategory.GetValueOrDefault(e.CategoryId!.Value) + Money.FromCents(sign * e.Amount.Cents);
                    proposing.Add((i, month));
                }
            }
            Add(changes[i].Before, 1);
            Add(changes[i].After, -1);
        }
        foreach (var month in shifts.Keys.ToList())
        {
            foreach (var zero in shifts[month].Where(x => x.Value.IsZero).Select(x => x.Key).ToList()) shifts[month].Remove(zero);
            if (shifts[month].Count == 0) shifts.Remove(month);
        }
        return new MovesProposal(changes, shifts, proposing);
    }

    [Fact]
    public void Proposals_made_by_hand_that_also_move_money_held_get_the_answers_two_whole_calculations_per_trial_give()
    {
        int oneAtATime = 0, kept = 0, cases = 0, wholeTrials = 0;
        for (var seed = 1; seed <= 300; seed++)
        {
            var (s, proposed, thisMonth) = Make(seed, months: 3 + seed % 10, far: seed % 7 == 0);
            if (proposed.Length == 0) continue;
            var proposal = ByHand(seed, s, proposed, thisMonth, out var changes);
            var untouched = Untouched(s, changes);

            var expected = MovesReference.Verify(proposal, untouched);
            var plan = CategoryChangeMoves.Verify(proposal, untouched, out CategoryChangeMoves.VerifyCost cost);

            Assert.True(expected.LeftOut.SequenceEqual(plan.LeftOut), $"Seed {seed}: left out {string.Join(",", plan.LeftOut)}, expected {string.Join(",", expected.LeftOut)}");
            Assert.True(expected.Shifts.SequenceEqual(plan.Shifts), $"Seed {seed}: kept moves differ");
            cases++;
            if (cost.Trials > 0) oneAtATime++;
            if (cost.Trials > 0 && plan.Shifts.Count > 0) kept++;
            wholeTrials += cost.WholeTrials;
        }
        // Some trials here have a month up to the one tried whose own figures differ while later months hold data: those are
        // left to whole calculations, and the answers still agree.
        Assert.True(oneAtATime >= 150 && kept >= 50 && wholeTrials >= 20, $"{cases} cases: {oneAtATime} one at a time, {kept} keeping a month, {wholeTrials} left to whole calculations");
    }

    [Fact]
    public void A_month_whose_move_changes_money_held_is_left_out_at_once_when_later_months_hold_data()
    {
        // By hand: a November row deleted, proposing to take its 80.00 back from Groceries. Every Available agrees, but 80.00
        // more is held from November on, and December holds data, so every later Unallocated differs by it: left out without
        // asking the whole calculations.
        var s = new Scenario().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300).Allocate(Dec, Fuel, 50);
        var row = new LedgerEntry(Nov15, Cash, D(-80), Groceries);
        s.Entries.Add(row);
        var changes = new[] { new ChangedTransaction([row], []) };
        var proposal = new MovesProposal(changes,
            new SortedDictionary<YearMonth, Dictionary<Guid, Money>> { [Nov] = new() { [Groceries] = D(-80) } },
            [(0, Nov)]);
        var untouched = Untouched(s, changes);

        var plan = CategoryChangeMoves.Verify(proposal, untouched, out CategoryChangeMoves.VerifyCost cost);

        Assert.Equal([Nov], plan.LeftOut);
        Assert.Equal(MovesReference.Verify(proposal, untouched).LeftOut, plan.LeftOut);
        Assert.Equal(1, cost.Trials);
        Assert.Equal(0, cost.WholeTrials);
    }

    [Fact]
    public void A_transfer_pair_id_shared_across_months_is_verified_by_whole_calculations_with_the_same_answer()
    {
        // Hand-made data: an untouched entry in November carries the pair id of an October leg the change touches, so whether the
        // October leg is lone could depend on November's entries. The trials do not allow for that; each is two whole calculations.
        var s = new Scenario().Income(Cash, new DateOnly(2026, 10, 1), 1000).Allocate(new YearMonth(2026, 10), Groceries, 50).Allocate(Nov, Fuel, 300);
        var pair = Guid.NewGuid();
        var leg = new LedgerEntry(new DateOnly(2026, 10, 20), Cash, D(-90), Groceries, House, TransferPairId: pair);
        var stray = new LedgerEntry(Nov15, House, D(90), null, Cash, TransferPairId: pair);
        var card = new LedgerEntry(new DateOnly(2026, 10, 5), CardA, D(-80), Fuel);
        var cash = new LedgerEntry(Nov15, Cash, D(-60), Fuel);
        s.Entries.AddRange([leg, stray, card, cash]);
        var changes = new[]
        {
            new ChangedTransaction([leg], [leg with { CategoryId = Power }]),
            new ChangedTransaction([card], [card with { CategoryId = Power }]),
            new ChangedTransaction([cash], [cash with { CategoryId = Power }]),
        };
        var untouched = Untouched(s, changes);
        var proposal = CategoryChangeMoves.Propose(s.Accounts, s.Categories, changes, Dec);

        var plan = CategoryChangeMoves.Verify(proposal, untouched, out CategoryChangeMoves.VerifyCost cost);

        var expected = MovesReference.Verify(proposal, untouched);
        Assert.Equal(expected.LeftOut, plan.LeftOut);
        Assert.Equal(expected.Shifts, plan.Shifts);
        Assert.Equal([new YearMonth(2026, 10)], plan.LeftOut);
        Assert.Equal(2 + 2 * 2, cost.Calculations);
    }

    // ---- Cost ----

    /// <summary>
    /// <paramref name="months"/> past months, each moving 20.00 of cash spending from Groceries to Fuel with plenty allocated, and
    /// <paramref name="extraCategories"/> more categories holding money; the first month also moves card spending out of a category
    /// it left overspent, which changes a figure, so the months fail together and are tried one at a time. With
    /// <paramref name="farRow"/>, one allocation dated 2206.
    /// </summary>
    private static (MovesPlan Plan, CategoryChangeMoves.VerifyCost Cost) LongRun(int months, int extraCategories, bool farRow = false)
    {
        var s = new Scenario().Income(Cash, Nov1, 1_000_000);
        if (farRow) s.Allocate(new YearMonth(2206, 3), Groceries, 1);
        var extra = Enumerable.Range(0, extraCategories).Select(i => Id(0x1000 + i)).ToList();
        s.Categories.AddRange(extra.Select(id => new Category(id, CategoryKind.Normal)));
        var changes = new List<ChangedTransaction>();
        var card = new LedgerEntry(Nov15, CardA, D(-80), Power);
        s.Entries.Add(card);
        changes.Add(new ChangedTransaction([card], [card with { CategoryId = Fuel }]));
        for (var i = 0; i < months; i++)
        {
            var m = Nov.AddMonths(i);
            s.Allocate(m, Groceries, 500).Allocate(m, Fuel, 500);
            foreach (var id in extra) s.Allocate(m, id, 10);
            var row = new LedgerEntry(new DateOnly(m.Year, m.Month, 10), Cash, D(-20), Groceries);
            s.Entries.Add(row);
            changes.Add(new ChangedTransaction([row], [row with { CategoryId = Fuel }]));
        }
        var plan = CategoryChangeMoves.Verify(CategoryChangeMoves.Propose(s.Accounts, s.Categories, changes, Nov.AddMonths(months)), Untouched(s, changes), out CategoryChangeMoves.VerifyCost cost);
        return (plan, cost);
    }

    [Fact]
    public void Months_tried_one_at_a_time_cost_a_number_of_months_worked_out_that_grows_with_the_months_not_their_square()
    {
        foreach (var months in new[] { 12, 24, 48, 96 })
        {
            var (plan, cost) = LongRun(months, extraCategories: 20);
            Assert.Equal([Nov], plan.LeftOut);
            Assert.Equal(2 * (months - 1), plan.Shifts.Count);
            // Two whole calculations with every month together; two per trial would be 2 + 2n of them.
            Assert.Equal(2, cost.Calculations);
            // Months worked out for every category: n in each of those two, then two per month tried and one more for the month
            // left out (two whole calculations per trial would be about 2n squared).
            Assert.Equal(2 * months + 2 * months + 1, cost.Months);
            Assert.Equal(0, cost.WholeTrials);
        }
    }

    [Fact]
    public void A_far_dated_row_adds_two_months_to_each_whole_calculation_and_none_to_the_trials()
    {
        // The budget's last data month is 180 years ahead, so a whole calculation covers 2,160 more months than the ones tried.
        var near = LongRun(24, extraCategories: 0, farRow: false).Cost;
        var far = LongRun(24, extraCategories: 0, farRow: true).Cost;
        // Each of the two whole calculations works out the empty stretch and the far month (2 more each); the trials stop at the
        // last month tried.
        Assert.Equal(near.Months + 2 * 2, far.Months);
    }

    [Fact]
    public void No_trial_of_a_proposal_is_left_to_whole_calculations()
    {
        int wholeTrials = 0, cases = 0;
        for (var seed = 1; seed <= 400; seed++)
        {
            var (s, changes, thisMonth) = Make(seed, months: 3 + seed % 12, far: seed % 5 == 0);
            if (changes.Length == 0) continue;
            CategoryChangeMoves.Verify(CategoryChangeMoves.Propose(s.Accounts, s.Categories, changes, thisMonth), Untouched(s, changes), out CategoryChangeMoves.VerifyCost cost);
            wholeTrials += cost.WholeTrials;
            cases++;
        }
        // A month kept holds what it held (or its Unallocated would differ), so a month up to the one tried never has figures of
        // its own that differ while later months hold data: the trials settle every case themselves.
        Assert.True(wholeTrials == 0, $"{wholeTrials} trials left to whole calculations in {cases} cases");
    }
}
