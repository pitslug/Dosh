using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;
using Budgeting.Engine.Scheduling;

namespace Budgeting.Api.Tests.Scheduled;

/// <summary>
/// Sweeps of pure moves through <see cref="OccurrenceMatcher.RefitAsync"/> (SPEC 4.15 R5 step 4), run in one unit of work
/// each and never saved, so hundreds of cases stay fast. Every case: a bill paid on every due date from its first occurrence
/// on or after 1 January 2026 through November 2026, edited on one of several December days.
/// </summary>
public class RefitSweepTests
{
    private static readonly int[] MonthDays = [1, 5, 14, 15, 16, 28, 29, 30, 31, 0];
    private static readonly int[] EditDays = [1, 10, 15, 20, 28];
    private static readonly DateOnly LastPaid = new(2026, 11, 30);

    private static ScheduleDto Monthly(int day) => day == 0
        ? new ScheduleDto(SchedulePatternKind.MonthlyLastDay, null, 1, null, null, null, null, 0, WeekendRule.None)
        : new ScheduleDto(SchedulePatternKind.MonthlyOnDay, null, 1, day, null, null, null, 0, WeekendRule.None);

    private static ScheduleDto Weekly(DateOnly anchor) =>
        new(SchedulePatternKind.EveryNWeeks, anchor, 1, null, null, null, null, 0, WeekendRule.None);

    private sealed record Outcome(List<DateOnly> Old, List<DateOnly?> Links, Schedule From, Schedule To, ScheduledItem Item);

    /// <summary>Builds the bill and its payments in a fresh unit of work, edits the schedule, re-fits, and returns what the rows link to.</summary>
    private static async Task<Outcome> RunAsync(FixedDateApp app, Guid cash, ScheduleDto from, ScheduleDto to, DateOnly today, DateOnly? unpaidMonth = null)
    {
        Outcome? outcome = null;
        await app.WithDbAsync(async db =>
        {
            var category = Guid.NewGuid();
            var item = new ScheduledItem { Name = "Sweep", Kind = ScheduledKind.Bill, AmountCents = 8000, CategoryId = category, AccountId = cash };
            ScheduleMapping.Apply(item, from);
            var fromSchedule = ScheduleMapping.ToEngine(item);
            item.StartDate = fromSchedule.NextOnOrAfter(new DateOnly(2026, 1, 1))!.Value;
            var old = fromSchedule.Occurrences(item.StartDate, LastPaid)
                .Where(d => unpaidMonth is not { } gap || d.Month != gap.Month).ToList();
            var rows = old.Select(d => new Transaction
            {
                AccountId = cash, Date = d, AmountCents = -8000, CategoryId = category, ScheduledItemId = item.Id, ScheduledDate = d,
            }).ToList();
            db.AddRange(rows);
            var before = ItemBefore.Of(item);
            ScheduleMapping.Apply(item, to);
            await new OccurrenceMatcher(db, new FixedClock(today)).RefitAsync(item, before);
            outcome = new Outcome(old, rows.Select(r => r.ScheduledItemId == item.Id ? r.ScheduledDate : null).ToList(), fromSchedule, ScheduleMapping.ToEngine(item), item);
        });
        return outcome!;
    }

    /// <summary>The checks every pure-move case must pass; a description of each failure, or none.</summary>
    private static IEnumerable<string> Problems(Outcome o, string name, int holes = 0, int? holeIndex = null)
    {
        var lost = Enumerable.Range(0, o.Links.Count).Where(i => o.Links[i] is null).ToList();
        if (lost.Count > 1 || (lost.Count == 1 && lost[0] != 0))
            yield return $"{name}: rows {string.Join(",", lost)} lost their links";
        var settled = o.Links.OfType<DateOnly>().Where(d => ScheduledRules.IsOccurrence(o.Item, d)).Distinct().Order().ToList();
        if (settled.Count != o.Links.OfType<DateOnly>().Count())
            yield return $"{name}: a link is shared or not an occurrence on or after the start";
        if (settled.Count != o.Old.Count - lost.Count)
            yield return $"{name}: {o.Old.Count} settled before, {settled.Count} after";
        if (settled.Count == 0) yield break;
        var run = o.To.Occurrences(settled[0], settled[^1]).ToList();
        if (run.Count - settled.Count != holes)
            yield return $"{name}: {run.Count - settled.Count} unpaid between the first and last settled, expected {holes}";
        else if (holeIndex is { } at && settled.Contains(run[at - (lost.Count == 1 ? 1 : 0)]))
            yield return $"{name}: the unpaid occurrence is not in the gap's position";
        var periodEnd = o.From.NextAfter(o.Old[^1])!.Value;
        if (settled[^1] >= periodEnd)
            yield return $"{name}: {settled[^1]:yyyy-MM-dd} is settled, after the latest payment's period (ends before {periodEnd:yyyy-MM-dd})";
    }

    [Fact]
    public async Task Every_monthly_day_move_on_every_edit_day_keeps_the_payments_as_a_consecutive_run()
    {
        using var app = new FixedDateApp("2026-12-01");
        var cash = await app.Api.CreateAccount("Sweep Cash", asAt: "2025-12-01");
        var problems = new List<string>();
        foreach (var fromDay in MonthDays)
            foreach (var toDay in MonthDays.Where(d => d != fromDay))
                foreach (var editDay in EditDays)
                {
                    var outcome = await RunAsync(app, cash, Monthly(fromDay), Monthly(toDay), new DateOnly(2026, 12, editDay));
                    problems.AddRange(Problems(outcome, $"monthly {fromDay} to {toDay} on {editDay} December"));
                }
        Assert.Empty(problems);
    }

    [Fact]
    public async Task Every_weekly_weekday_move_on_every_edit_day_keeps_the_payments_as_a_consecutive_run()
    {
        using var app = new FixedDateApp("2026-12-01");
        var cash = await app.Api.CreateAccount("Sweep Cash", asAt: "2025-12-01");
        // 1 to 7 January 2026 hold one of each weekday.
        var anchors = Enumerable.Range(1, 7).Select(d => new DateOnly(2026, 1, d)).ToList();
        var problems = new List<string>();
        foreach (var from in anchors)
            foreach (var to in anchors.Where(a => a != from))
                foreach (var editDay in EditDays)
                {
                    var outcome = await RunAsync(app, cash, Weekly(from), Weekly(to), new DateOnly(2026, 12, editDay));
                    problems.AddRange(Problems(outcome, $"weekly {from.DayOfWeek} to {to.DayOfWeek} on {editDay} December"));
                }
        Assert.Empty(problems);
    }

    [Fact]
    public async Task A_month_never_paid_stays_exactly_one_unpaid_occurrence_in_its_place_after_every_monthly_move()
    {
        using var app = new FixedDateApp("2026-12-01");
        var cash = await app.Api.CreateAccount("Sweep Cash", asAt: "2025-12-01");
        var problems = new List<string>();
        foreach (var fromDay in MonthDays)
            foreach (var toDay in MonthDays.Where(d => d != fromDay))
                foreach (var editDay in EditDays)
                {
                    // June never paid: the sixth occurrence from the first (index 5).
                    var outcome = await RunAsync(app, cash, Monthly(fromDay), Monthly(toDay), new DateOnly(2026, 12, editDay), unpaidMonth: new DateOnly(2026, 6, 1));
                    problems.AddRange(Problems(outcome, $"monthly {fromDay} to {toDay} on {editDay} December, June unpaid", holes: 1, holeIndex: 5));
                }
        Assert.Empty(problems);
    }
}
