using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;

namespace Budgeting.Api.Tests.Scheduled;

/// <summary>
/// Sweeps of pure moves made with the start date left alone (SPEC 4.15 R5 step 4), each in one unit of work that is never
/// saved, so thousands of cases stay fast. Every case: a bill paid on every due date from its first occurrence on or after
/// its start up to the day before the edit, the start date carried as <see cref="ScheduledItemService"/> carries it. The
/// expected counterpart of each occurrence is worked out here by a second, separate implementation of the rule, from the
/// schedule definitions alone. The matcher no longer reads today, so the edit day changes only how much history is paid.
/// </summary>
public class RefitSweepTests
{
    private static readonly int[] MonthDays = [1, 5, 14, 15, 16, 28, 29, 30, 31, 0];

    /// <summary>The 1st, 15th and last day of February, April, July, November and December 2026.</summary>
    private static readonly DateOnly[] EditDays = [.. new[] { 2, 4, 7, 11, 12 }.SelectMany(m => new[]
        { new DateOnly(2026, m, 1), new DateOnly(2026, m, 15), new DateOnly(2026, m, DateTime.DaysInMonth(2026, m)) })];

    private static readonly YearMonth December = new(2026, 12);

    /// <summary>A schedule as the test sees it: a monthly day (0 the last day), or an anchor and a number of weeks.</summary>
    private sealed record Def(int? Day, DateOnly? Anchor, int Weeks)
    {
        public static Def Monthly(int day) => new(day, null, 0);
        public static Def EveryWeeks(DateOnly anchor, int weeks) => new(null, anchor, weeks);

        public ScheduleDto Dto => Day is { } d
            ? d == 0
                ? new ScheduleDto(SchedulePatternKind.MonthlyLastDay, null, 1, null, null, null, null, 0, WeekendRule.None)
                : new ScheduleDto(SchedulePatternKind.MonthlyOnDay, null, 1, d, null, null, null, 0, WeekendRule.None)
            : new ScheduleDto(SchedulePatternKind.EveryNWeeks, Anchor, Weeks, null, null, null, null, 0, WeekendRule.None);

        public override string ToString() => Day is { } d ? (d == 0 ? "last" : d.ToString(System.Globalization.CultureInfo.InvariantCulture)) : $"{Anchor:ddd d MMM}/{Weeks}w";
    }

    /// <summary>
    /// The second implementation: an old occurrence's counterpart from the two definitions. Monthly: with dd the new day less
    /// the old (last = 31), the same month for |dd| up to 15, the next month for dd of -16 or less, the previous for 16 or
    /// more. Weekly: the anchor difference brought into (-P/2, P/2], a tie going the way of the raw difference.
    /// </summary>
    private static DateOnly Expected(Def from, Def to, DateOnly old)
    {
        if (from.Day is { } a && to.Day is { } b)
        {
            int dd = (b == 0 ? 31 : b) - (a == 0 ? 31 : a);
            var month = new YearMonth(old.Year, old.Month).AddMonths(dd >= 16 ? -1 : dd <= -16 ? 1 : 0);
            var day = b == 0 ? 31 : b;
            return new DateOnly(month.Year, month.Month, Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)));
        }
        int period = 7 * from.Weeks, raw = to.Anchor!.Value.DayNumber - from.Anchor!.Value.DayNumber, s = ((raw % period) + period) % period;
        if (2 * s > period || (2 * s == period && raw < 0)) s -= period;
        return old.AddDays(s);
    }

    private sealed record Run(Schedule From, DateOnly OldStart, List<DateOnly> Paid, Schedule To, DateOnly NewStart, List<DateOnly?> Links,
        DateOnly BackStart, List<DateOnly?> BackLinks);

    /// <summary>Builds the bill and its payments, moves it as the service does with the start left alone, re-fits, then moves it back.</summary>
    private static async Task<Run> RunAsync(FixedDateApp app, Guid cash, Def from, Def to, DateOnly editDay, DateOnly? start = null, int? unpaidMonth = null)
    {
        Run? run = null;
        await app.WithDbAsync(async db =>
        {
            var category = Guid.NewGuid();
            var item = new ScheduledItem { Name = "Sweep", Kind = ScheduledKind.Bill, AmountCents = 8000, CategoryId = category, AccountId = cash };
            ScheduleMapping.Apply(item, from.Dto);
            var fromSchedule = ScheduleMapping.ToEngine(item);
            item.StartDate = start ?? fromSchedule.NextOnOrAfter(new DateOnly(2026, 1, 1))!.Value;
            var oldStart = item.StartDate;
            var paid = item.StartDate < editDay
                ? fromSchedule.Occurrences(oldStart, editDay.AddDays(-1)).Where(d => d.Month != unpaidMonth).ToList()
                : [];
            var rows = paid.Select(d => new Transaction
            {
                AccountId = cash, Date = d, AmountCents = -8000, CategoryId = category, ScheduledItemId = item.Id, ScheduledDate = d,
            }).ToList();
            db.AddRange(rows);
            var matcher = new OccurrenceMatcher(db);

            async Task MoveAsync(Def next)
            {
                var before = ItemBefore.Of(item);
                ScheduleMapping.Apply(item, next.Dto);
                if (OccurrenceMatcher.StartAfterPureMove(before, item) is { } carried)
                {
                    item.StartDate = carried;
                    before = before with { StartFollows = true };
                }
                await matcher.RefitAsync(item, before);
            }

            await MoveAsync(to);
            var toSchedule = ScheduleMapping.ToEngine(item);
            var newStart = item.StartDate;
            var links = rows.Select(r => r.ScheduledItemId == item.Id ? r.ScheduledDate : null).ToList();
            await MoveAsync(from);
            run = new Run(fromSchedule, oldStart, paid, toSchedule, newStart, links, item.StartDate,
                rows.Select(r => r.ScheduledItemId == item.Id ? r.ScheduledDate : null).ToList());
        });
        return run!;
    }

    private static DateOnly? NextDue(Schedule schedule, DateOnly start, IEnumerable<DateOnly> settled) =>
        new BillNeed(Money.FromCents(8000), schedule, start, settled).NextUnpaid();

    /// <summary>The one-way checks against the second implementation, and the there-and-back checks.</summary>
    private static IEnumerable<string> Problems(Run o, Def from, Def to, string name)
    {
        var old = o.From.Occurrences(o.OldStart, new DateOnly(2027, 6, 30)).ToList();
        var oldPaid = o.Paid.ToHashSet();
        // The start keeps its distance before the first old occurrence's counterpart, and stays after the counterpart of
        // the old occurrence before that.
        var expectedStart = o.OldStart.AddDays(Expected(from, to, old[0]).DayNumber - old[0].DayNumber);
        var prior = o.From.Occurrences(old[0].AddDays(-70), old[0].AddDays(-1)).Last();
        if (expectedStart <= Expected(from, to, prior)) expectedStart = Expected(from, to, prior).AddDays(1);
        if (o.NewStart != expectedStart) yield return $"{name}: start carried to {o.NewStart:yyyy-MM-dd}, expected {expectedStart:yyyy-MM-dd}";
        for (var i = 0; i < o.Paid.Count; i++)
            if (o.Links[i] != Expected(from, to, o.Paid[i]))
            {
                yield return $"{name}: the payment for {o.Paid[i]:yyyy-MM-dd} links to {o.Links[i]:yyyy-MM-dd}, expected {Expected(from, to, o.Paid[i]):yyyy-MM-dd}";
                yield break;
            }
        var newPaid = o.Links.OfType<DateOnly>().ToHashSet();
        // The new occurrences from the new start are exactly the counterparts of the old ones: none appears unpaid
        // without a counterpart, and each pair is paid on both sides or neither.
        var mapped = old.Select(d => Expected(from, to, d)).ToList();
        if (!o.To.Occurrences(o.NewStart, mapped[^1]).SequenceEqual(mapped)) yield return $"{name}: the new occurrences do not pair one for one with the old";
        if (old.Any(d => oldPaid.Contains(d) != newPaid.Contains(Expected(from, to, d)))) yield return $"{name}: an unpaid occurrence appeared or disappeared";
        var oldNext = NextDue(o.From, o.OldStart, oldPaid)!.Value;
        var newNext = NextDue(o.To, o.NewStart, newPaid);
        if (newNext != Expected(from, to, oldNext)) yield return $"{name}: next due {newNext:yyyy-MM-dd}, expected {Expected(from, to, oldNext):yyyy-MM-dd}";
        // December's Needed is unchanged unless an unpaid occurrence's counterpart is in another month.
        var crosses = old.Where(d => d <= new DateOnly(2027, 1, 31) && !oldPaid.Contains(d)).Any(d => YearMonth.From(d) != YearMonth.From(Expected(from, to, d)));
        var neededBefore = new BillNeed(Money.FromCents(8000), o.From, o.OldStart, oldPaid).NeededForMonth(December, DayOfWeek.Friday, Money.Zero);
        var neededAfter = new BillNeed(Money.FromCents(8000), o.To, o.NewStart, newPaid).NeededForMonth(December, DayOfWeek.Friday, Money.Zero);
        if (!crosses && neededBefore != neededAfter) yield return $"{name}: December needed {neededBefore} before, {neededAfter} after";
        // There and back: every link, the start date and the next due exactly as before.
        if (o.BackStart != o.OldStart) yield return $"{name}, and back: start {o.BackStart:yyyy-MM-dd}, was {o.OldStart:yyyy-MM-dd}";
        for (var i = 0; i < o.Paid.Count; i++)
            if (o.BackLinks[i] != o.Paid[i])
            {
                yield return $"{name}, and back: the payment for {o.Paid[i]:yyyy-MM-dd} links to {o.BackLinks[i]:yyyy-MM-dd}";
                yield break;
            }
        if (NextDue(o.From, o.BackStart, o.BackLinks.OfType<DateOnly>()) != oldNext) yield return $"{name}, and back: the next due moved";
    }

    private static async Task<List<string>> SweepAsync(IEnumerable<(Def From, Def To)> pairs, DateOnly? start = null, int? unpaidMonth = null)
    {
        using var app = new FixedDateApp("2026-12-01");
        var cash = await app.Api.CreateAccount("Sweep Cash", asAt: "2025-12-01");
        var problems = new List<string>();
        foreach (var (from, to) in pairs)
            foreach (var editDay in EditDays)
                problems.AddRange(Problems(await RunAsync(app, cash, from, to, editDay, start, unpaidMonth), from, to, $"{from} to {to} edited {editDay:yyyy-MM-dd}"));
        return problems;
    }

    private static IEnumerable<(Def, Def)> MonthlyPairs() =>
        MonthDays.SelectMany(a => MonthDays.Where(b => b != a).Select(b => (Def.Monthly(a), Def.Monthly(b))));

    [Fact]
    public async Task Every_monthly_day_move_pairs_exactly_in_the_rules_direction_and_back() => Assert.Empty(await SweepAsync(MonthlyPairs()));

    [Fact]
    public async Task Every_monthly_day_move_with_a_start_not_on_the_old_day_pairs_exactly_and_back() =>
        Assert.Empty(await SweepAsync(MonthlyPairs(), start: new DateOnly(2026, 1, 20)));

    [Fact]
    public async Task A_month_never_paid_stays_one_unpaid_occurrence_in_its_place_after_every_monthly_move_and_back() =>
        Assert.Empty(await SweepAsync(MonthlyPairs(), unpaidMonth: 6));

    [Fact]
    public async Task Every_weekly_weekday_move_pairs_exactly_in_the_rules_direction_and_back()
    {
        // 1 to 7 January 2026 hold one of each weekday.
        var anchors = Enumerable.Range(1, 7).Select(d => new DateOnly(2026, 1, d)).ToList();
        Assert.Empty(await SweepAsync(anchors.SelectMany(a => anchors.Where(b => b != a).Select(b => (Def.EveryWeeks(a, 1), Def.EveryWeeks(b, 1))))));
    }

    [Fact]
    public async Task Every_fortnightly_anchor_move_of_1_to_13_days_pairs_exactly_in_the_rules_direction_and_back()
    {
        var anchor = new DateOnly(2026, 1, 5);
        Assert.Empty(await SweepAsync(Enumerable.Range(1, 13).Select(s => (Def.EveryWeeks(anchor, 2), Def.EveryWeeks(anchor.AddDays(s), 2)))));
    }
}
