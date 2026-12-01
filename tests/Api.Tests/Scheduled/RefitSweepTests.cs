using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;

namespace Budgeting.Api.Tests.Scheduled;

/// <summary>
/// Sweeps of pure moves made with the start date left alone (SPEC 4.15 R5 step 4), each in one unit of work that is never
/// saved, so hundreds of cases stay fast. Every case: a bill paid on every due date from its first occurrence on or after
/// its start through November 2026, edited on one of several December days, the start date carried as
/// <see cref="ScheduledItemService"/> carries it. Old and new occurrences must pair off exactly.
/// </summary>
public class RefitSweepTests
{
    private static readonly int[] MonthDays = [1, 5, 14, 15, 16, 28, 29, 30, 31, 0];
    private static readonly int[] EditDays = [1, 10, 15, 20, 28];
    private static readonly DateOnly LastPaid = new(2026, 11, 30);
    private static readonly YearMonth December = new(2026, 12);

    private static ScheduleDto Monthly(int day) => day == 0
        ? new ScheduleDto(SchedulePatternKind.MonthlyLastDay, null, 1, null, null, null, null, 0, WeekendRule.None)
        : new ScheduleDto(SchedulePatternKind.MonthlyOnDay, null, 1, day, null, null, null, 0, WeekendRule.None);

    private static ScheduleDto EveryWeeks(DateOnly anchor, int n) =>
        new(SchedulePatternKind.EveryNWeeks, anchor, n, null, null, null, null, 0, WeekendRule.None);

    private sealed record Outcome(
        DateOnly Today, Schedule From, DateOnly OldStart, List<DateOnly> Paid, Schedule To, DateOnly NewStart, List<DateOnly?> Links);

    /// <summary>Builds the bill and its payments, edits the schedule as the service does with the start left alone, and re-fits.</summary>
    private static async Task<Outcome> RunAsync(FixedDateApp app, Guid cash, ScheduleDto from, ScheduleDto to, DateOnly today,
        DateOnly? start = null, int? unpaidMonth = null)
    {
        Outcome? outcome = null;
        await app.WithDbAsync(async db =>
        {
            var category = Guid.NewGuid();
            var item = new ScheduledItem { Name = "Sweep", Kind = ScheduledKind.Bill, AmountCents = 8000, CategoryId = category, AccountId = cash };
            ScheduleMapping.Apply(item, from);
            var fromSchedule = ScheduleMapping.ToEngine(item);
            item.StartDate = start ?? fromSchedule.NextOnOrAfter(new DateOnly(2026, 1, 1))!.Value;
            var oldStart = item.StartDate;
            var paid = fromSchedule.Occurrences(oldStart, LastPaid).Where(d => d.Month != unpaidMonth).ToList();
            var rows = paid.Select(d => new Transaction
            {
                AccountId = cash, Date = d, AmountCents = -8000, CategoryId = category, ScheduledItemId = item.Id, ScheduledDate = d,
            }).ToList();
            db.AddRange(rows);
            var matcher = new OccurrenceMatcher(db, new FixedClock(today));
            var before = ItemBefore.Of(item);
            ScheduleMapping.Apply(item, to);
            if (matcher.StartAfterPureMove(before, item) is { } carried)
            {
                item.StartDate = carried;
                before = before with { StartFollows = true };
            }
            await matcher.RefitAsync(item, before);
            outcome = new Outcome(today, fromSchedule, oldStart, paid, ScheduleMapping.ToEngine(item), item.StartDate,
                rows.Select(r => r.ScheduledItemId == item.Id ? r.ScheduledDate : null).ToList());
        });
        return outcome!;
    }

    /// <summary>Exact pairing: the i-th old occurrence from the old start is the i-th new one from the new start.</summary>
    private static IEnumerable<string> Problems(Outcome o, string name)
    {
        var old = o.From.Occurrences(o.OldStart, new DateOnly(2027, 3, 31)).ToList();
        var fresh = o.To.Occurrences(o.NewStart, new DateOnly(2027, 6, 30)).ToList();
        DateOnly Counterpart(DateOnly d) => fresh[old.IndexOf(d)];
        var oldPaid = o.Paid.ToHashSet();

        // The start moves only a few days, to the first old occurrence's counterpart.
        if (Math.Abs(o.NewStart.DayNumber - old[0].DayNumber) >= old[1].DayNumber - old[0].DayNumber)
            yield return $"{name}: the start moved from {o.OldStart:yyyy-MM-dd} to {o.NewStart:yyyy-MM-dd}";
        // Every payment keeps a link, to its own occurrence's counterpart.
        for (var i = 0; i < o.Paid.Count; i++)
            if (o.Links[i] != Counterpart(o.Paid[i]))
            {
                yield return $"{name}: the payment for {o.Paid[i]:yyyy-MM-dd} links to {o.Links[i]:yyyy-MM-dd}, not {Counterpart(o.Paid[i]):yyyy-MM-dd}";
                yield break;
            }
        var newPaid = o.Links.OfType<DateOnly>().ToHashSet();
        if (newPaid.Count != oldPaid.Count) yield return $"{name}: {oldPaid.Count} settled before, {newPaid.Count} after";
        // No unpaid occurrence appears or disappears: each pair is paid on both sides or neither. Before today, the count
        // is unchanged unless an unpaid occurrence's counterpart is on the other side of today.
        int unpaidBefore = old.Count(d => d < o.Today && !oldPaid.Contains(d)), unpaidAfter = fresh.Count(d => d < o.Today && !newPaid.Contains(d));
        var straddles = old.Where(d => !oldPaid.Contains(d)).Count(d => (d < o.Today) != (Counterpart(d) < o.Today));
        if (straddles == 0 && unpaidBefore != unpaidAfter)
            yield return $"{name}: {unpaidBefore} unpaid before today before the move, {unpaidAfter} after";
        // The next due is the counterpart of the old next due.
        var oldNext = new BillNeed(Money.FromCents(8000), o.From, o.OldStart, oldPaid).NextUnpaid()!.Value;
        var newNext = new BillNeed(Money.FromCents(8000), o.To, o.NewStart, newPaid).NextUnpaid();
        if (newNext != Counterpart(oldNext)) yield return $"{name}: next due {newNext:yyyy-MM-dd}, expected {Counterpart(oldNext):yyyy-MM-dd}";
        // December's Needed is unchanged unless an unpaid occurrence's counterpart is in another month.
        var crosses = old.Where(d => d <= new DateOnly(2027, 1, 31) && !oldPaid.Contains(d)).Any(d => YearMonth.From(d) != YearMonth.From(Counterpart(d)));
        var neededBefore = new BillNeed(Money.FromCents(8000), o.From, o.OldStart, oldPaid).NeededForMonth(December, DayOfWeek.Friday, Money.Zero);
        var neededAfter = new BillNeed(Money.FromCents(8000), o.To, o.NewStart, newPaid).NeededForMonth(December, DayOfWeek.Friday, Money.Zero);
        if (!crosses && neededBefore != neededAfter) yield return $"{name}: December needed {neededBefore} before, {neededAfter} after";
    }

    private static async Task<List<string>> MonthlySweepAsync(DateOnly? start = null, int? unpaidMonth = null)
    {
        using var app = new FixedDateApp("2026-12-01");
        var cash = await app.Api.CreateAccount("Sweep Cash", asAt: "2025-12-01");
        var problems = new List<string>();
        foreach (var fromDay in MonthDays)
            foreach (var toDay in MonthDays.Where(d => d != fromDay))
                foreach (var editDay in EditDays)
                    problems.AddRange(Problems(
                        await RunAsync(app, cash, Monthly(fromDay), Monthly(toDay), new DateOnly(2026, 12, editDay), start, unpaidMonth),
                        $"monthly {fromDay} to {toDay} on {editDay} December"));
        return problems;
    }

    [Fact]
    public async Task Every_monthly_day_move_pairs_old_and_new_occurrences_exactly() => Assert.Empty(await MonthlySweepAsync());

    [Fact]
    public async Task Every_monthly_day_move_with_a_start_not_on_the_old_day_pairs_exactly() =>
        Assert.Empty(await MonthlySweepAsync(start: new DateOnly(2026, 1, 20)));

    [Fact]
    public async Task A_month_never_paid_stays_exactly_one_unpaid_occurrence_in_its_place_after_every_monthly_move() =>
        Assert.Empty(await MonthlySweepAsync(unpaidMonth: 6));

    [Fact]
    public async Task Every_weekly_weekday_move_pairs_old_and_new_occurrences_exactly()
    {
        using var app = new FixedDateApp("2026-12-01");
        var cash = await app.Api.CreateAccount("Sweep Cash", asAt: "2025-12-01");
        // 1 to 7 January 2026 hold one of each weekday.
        var anchors = Enumerable.Range(1, 7).Select(d => new DateOnly(2026, 1, d)).ToList();
        var problems = new List<string>();
        foreach (var from in anchors)
            foreach (var to in anchors.Where(a => a != from))
                foreach (var editDay in EditDays)
                    problems.AddRange(Problems(await RunAsync(app, cash, EveryWeeks(from, 1), EveryWeeks(to, 1), new DateOnly(2026, 12, editDay)),
                        $"weekly {from.DayOfWeek} to {to.DayOfWeek} on {editDay} December"));
        Assert.Empty(problems);
    }

    [Fact]
    public async Task Every_fortnightly_anchor_move_of_1_to_13_days_pairs_old_and_new_occurrences_exactly()
    {
        using var app = new FixedDateApp("2026-12-01");
        var cash = await app.Api.CreateAccount("Sweep Cash", asAt: "2025-12-01");
        var anchor = new DateOnly(2026, 1, 5);
        var problems = new List<string>();
        for (var shift = 1; shift <= 13; shift++)
            foreach (var editDay in EditDays)
                problems.AddRange(Problems(await RunAsync(app, cash, EveryWeeks(anchor, 2), EveryWeeks(anchor.AddDays(shift), 2), new DateOnly(2026, 12, editDay)),
                    $"fortnightly moved {shift} days on {editDay} December"));
        Assert.Empty(problems);
    }
}
