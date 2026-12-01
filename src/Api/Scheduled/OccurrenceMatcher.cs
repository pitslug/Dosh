using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;
using Budgeting.Engine;
using Budgeting.Engine.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Scheduled;

/// <summary>
/// An item's schedule and start date as they were before an edit, which a re-fit maps old links from.
/// <see cref="StartFollows"/> is true when a pure move carried the start date with the schedule
/// (<see cref="OccurrenceMatcher.StartAfterPureMove"/>): links on or after the old start are then paired, not history.
/// </summary>
public readonly record struct ItemBefore(Schedule Schedule, DateOnly StartDate, bool StartFollows = false)
{
    /// <summary>Captures the item as it stands now; call before the edit is applied.</summary>
    public static ItemBefore Of(ScheduledItem item) => new(ScheduleMapping.ToEngine(item), item.StartDate);
}

/// <summary>
/// Links a real transaction to the bill or pay occurrence it settles, by setting <c>ScheduledItemId</c> and
/// <c>ScheduledDate</c>. Changes the row in the unit of work only; the caller's single SaveChanges stores it.
/// The rules are SPEC 4.15 (R2 to R5):
/// <list type="bullet">
/// <item>A bill matches money out of the bill's category. That includes the cash side of a transfer that carries
/// the category, which is how a loan repayment is recorded.</item>
/// <item>A pay matches money in that is income or uncategorised, on the pay's account (a pay with no account: on a
/// cash account), whose memo or one of whose payee's names holds the pay's name as whole words.</item>
/// <item>An automatic link needs the amount between half and double the item's (<see cref="AmountFits"/>).</item>
/// <item>A bill payment settles the earliest unsettled occurrence due from <see cref="DaysAfterDue"/> days before
/// it to <see cref="DaysBeforeDue"/> days after it; with none, the earliest from <see cref="FallBackDays"/> days
/// before to 26 days before. A pay takes the unsettled occurrence in the window nearest the payment, the later on a
/// tie. Never before the item's start date.</item>
/// </list>
/// Splits are never matched, and neither is a transfer that carries no category.
/// </summary>
public sealed class OccurrenceMatcher(AppDbContext db)
{
    /// <summary>Payees whose stored names this unit of work has already loaded; later changes are seen through the tracker.</summary>
    private readonly HashSet<Guid> _namesLoaded = [];

    /// <summary>A payment up to this many days before the due date can settle it.</summary>
    public const int DaysBeforeDue = 10;

    /// <summary>A payment up to this many days after the due date can settle it.</summary>
    public const int DaysAfterDue = 25;

    /// <summary>A late bill payment with nothing unsettled in its window settles the oldest gap up to this many days before it.</summary>
    public const int FallBackDays = 100;

    private List<ScheduledItem>? _items;
    private Dictionary<Guid, AccountGroup>? _groups;

    /// <summary>
    /// Keeps the row's link while the row still fits its item and, if the row's date changed, the linked
    /// occurrence is still inside the window for the new date. Otherwise clears the link and links the row by the
    /// automatic rules (R2 to R4), or leaves it unlinked.
    /// </summary>
    /// <param name="row">The row, as it now stands in the unit of work.</param>
    /// <param name="isSplit">True when the row is split into lines; splits never settle anything.</param>
    /// <param name="dateChanged">False when the edit kept the row's date, so a link the user chose outside the window survives.</param>
    public async Task MatchAsync(Transaction row, bool isSplit = false, bool dateChanged = true)
    {
        var items = await ItemsAsync();
        var group = await GroupOfAsync(row.AccountId);
        if (row.ScheduledItemId is Guid currentId
            && row.ScheduledDate is { } currentDate
            && items.FirstOrDefault(i => i.Id == currentId) is { } current
            && Fits(row, current, group, isSplit)
            && (!dateChanged || InWindow(row.Date, currentDate)))
            return;

        row.ScheduledItemId = null;
        row.ScheduledDate = null;
        if (await AutoMatchAsync(row, group, isSplit, except: null) is { } chosen)
        {
            row.ScheduledItemId = chosen.Item.Id;
            row.ScheduledDate = chosen.Date;
        }
    }

    /// <summary>
    /// Links the row to an occurrence the user chose. The row must fit the item as an automatic match would (the
    /// pay-name and amount tests aside), the date must be an occurrence on or after the item's start, and no other
    /// transaction may already settle that occurrence.
    /// </summary>
    public async Task LinkAsync(Transaction row, Guid itemId, DateOnly date, bool isSplit)
    {
        var item = (await ItemsAsync()).FirstOrDefault(i => i.Id == itemId)
            ?? throw ApiProblem.BadInput($"There is no scheduled item with id {itemId}.");
        if (isSplit || row.IsStartingBalance || (row.IsTransfer && (item.Kind == ScheduledKind.Pay || row.CategoryId is null)))
            throw ApiProblem.BadInput("A split, a starting balance or a transfer with no category cannot settle a bill or pay.");
        switch (await CheckLinkAsync(row, item, date, isSplit, keepsEarlier: false))
        {
            case LinkProblem.DoesNotFit:
                throw ApiProblem.BadInput(item.Kind == ScheduledKind.Bill
                    ? $"Only money out of {item.Name}'s category can settle it."
                    : $"Only income or uncategorised money in{(item.AccountId is null ? " on a cash account" : " on its account")} can settle {item.Name}.");
            case LinkProblem.NotAnOccurrence:
                throw ApiProblem.BadInput($"{item.Name} is not due on {date:yyyy-MM-dd}. Choose one of its occurrences on or after {item.StartDate:yyyy-MM-dd}.");
            case LinkProblem.Taken:
                throw ApiProblem.Conflict($"Another transaction already settles {item.Name} due {date:yyyy-MM-dd}. Unlink it first.");
        }
        row.ScheduledItemId = itemId;
        row.ScheduledDate = date;
    }

    /// <summary>
    /// Sets the link an undo or redo puts back (docs/SPEC.md 4.14); the only code undo uses to set a link. A row whose target
    /// has no link ends with none and is not matched (the person may have unlinked it on purpose). A target link is kept,
    /// with no amount or name test, only if the one check made before any link passes (<see cref="CheckLinkAsync"/>,
    /// keeping a link to a date before the start date as history); otherwise the row is matched as an edited row is. The
    /// caller clears the links of every row it restores first, so a row it restores later never finds an occurrence held
    /// by one it moved.
    /// </summary>
    public async Task RestoreAsync(Transaction row, Guid? itemId, DateOnly? date, bool isSplit)
    {
        row.ScheduledItemId = null;
        row.ScheduledDate = null;
        if (itemId is not Guid id || date is not DateOnly on) return;
        if ((await ItemsAsync()).FirstOrDefault(i => i.Id == id) is { } item
            && await CheckLinkAsync(row, item, on, isSplit, keepsEarlier: true) == LinkProblem.None)
        {
            row.ScheduledItemId = id;
            row.ScheduledDate = on;
            return;
        }
        await MatchAsync(row, isSplit, dateChanged: true);
    }

    /// <summary>
    /// Re-fits an item's links after its schedule, start date, kind, category or account changed (SPEC 4.15 R5). Every
    /// row linked to it either stays, stays as history (a pattern date before the start date), or is released;
    /// released rows are unlinked first, then matched again in date and id order, first to this item with no amount or
    /// name test, then to any other. A released row that takes nothing goes back to its old link as history if that was
    /// before the start date and it still fits, otherwise it ends unlinked. Refused with 409, before anything changes,
    /// when a released row is reconciled and its link is not before the start date. Changes the unit of work only.
    /// </summary>
    /// <param name="item">The edited, tracked item; every match this runs uses it, not the cached copy.</param>
    /// <param name="before">The schedule and start date before the edit, from which old links are mapped to new occurrences.</param>
    /// <param name="unpaidFrom">
    /// For a loan's new next-due date (4.8): no row dated before it stays or becomes linked to an occurrence on or
    /// after it, and rows dated before it are not matched again.
    /// </param>
    public async Task RefitAsync(ScheduledItem item, ItemBefore before, DateOnly? unpaidFrom = null)
    {
        await UseEditedAsync(item);
        var stored = await db.Set<Transaction>().Where(t => t.ScheduledItemId == item.Id).ToListAsync();
        var linked = stored.Concat(db.Set<Transaction>().Local)
            .Where(t => t.ScheduledItemId == item.Id && t.ScheduledDate is not null && db.Entry(t).State != EntityState.Deleted)
            .Distinct()
            .ToList();
        var schedule = ScheduleMapping.ToEngine(item);
        // A link before this is history. When a pure move carried the start date, links from the old start on are paired
        // with new occurrences, so only those before both starts are history.
        var historyBefore = before.StartFollows && before.StartDate < item.StartDate ? before.StartDate : item.StartDate;

        // 1 and 2: decide every row before changing any, so a refusal leaves the unit of work as it was.
        var released = new List<(Transaction Row, DateOnly OldDate, AccountGroup Group)>();
        foreach (var row in linked)
        {
            var old = row.ScheduledDate!.Value;
            var group = await GroupOfAsync(row.AccountId);
            var fits = Fits(row, item, group);
            var stays = fits && ScheduledRules.IsOccurrence(item, old)
                && !(unpaidFrom is { } u && row.Date < u && old >= u);
            // History: a link before the start that is a date of the new pattern, or a real occurrence of the old one (a
            // payment that settled an old occurrence is never re-used for a new one once the start has moved past it).
            var history = fits && old < historyBefore && (schedule.Occurrences(old, old).Any() || before.Schedule.Occurrences(old, old).Any());
            if (stays || history) continue;
            if (row.State == TransactionState.Reconciled)
            {
                if (old < historyBefore) continue;
                throw ApiProblem.Conflict($"This change would unlink a reconciled transaction dated {row.Date:yyyy-MM-dd} from {item.Name}. Unlock it first.");
            }
            released.Add((row, old, group));
        }

        // 3. Clear every released link before any matching, so no released row is blocked by another's old link.
        foreach (var (row, _, _) in released)
        {
            row.ScheduledItemId = null;
            row.ScheduledDate = null;
        }

        // 4. Match in date then id order; each match sees the links set before it. The mapping from old to new
        // occurrences is decided once for the whole edit.
        var map = MapperFor(before, item);
        foreach (var (row, old, group) in released.OrderBy(r => r.Row.Date).ThenBy(r => r.Row.Id))
        {
            if (unpaidFrom is { } u && row.Date < u) continue;
            if (await OwnItemOccurrenceAsync(row, item, before, map, group, old) is { } own)
            {
                row.ScheduledItemId = item.Id;
                row.ScheduledDate = own;
                continue;
            }
            if (await AutoMatchAsync(row, group, isSplit: false, except: item.Id) is { } chosen)
            {
                row.ScheduledItemId = chosen.Item.Id;
                row.ScheduledDate = chosen.Date;
            }
        }

        // 5. A released row that took nothing goes back to a link before the start date as history while it still fits.
        foreach (var (row, old, group) in released)
        {
            if (row.ScheduledItemId is not null) continue;
            if (old < historyBefore && Fits(row, item, group))
            {
                row.ScheduledItemId = item.Id;
                row.ScheduledDate = old;
            }
        }
    }

    /// <summary>
    /// A released row's own item (R5 step 4), with no amount or name test: the occurrence <paramref name="map"/> gives the
    /// old link, when the old link is an occurrence of the old schedule on or after the new start date and the mapped
    /// occurrence is on or after it and unsettled. Otherwise the occurrence R3 gives. Never judged by the payment's own
    /// date. Null when the item is inactive or the row does not fit it.
    /// </summary>
    private async Task<DateOnly?> OwnItemOccurrenceAsync(Transaction row, ScheduledItem item, ItemBefore before, Func<DateOnly, DateOnly?> map,
        AccountGroup group, DateOnly old)
    {
        if (!item.IsActive || !Fits(row, item, group)) return null;
        var linked = await LinkedDatesAsync(item.Id, row);
        var pairedFrom = before.StartFollows ? before.StartDate : item.StartDate;
        if (old >= pairedFrom && before.Schedule.Occurrences(old, old).Any()
            && map(old) is { } mapped && mapped >= item.StartDate && !linked.Contains(mapped))
            return mapped;
        return Occurrence(row, item, linked);
    }

    /// <summary>
    /// The start date a pure move carries with it (SPEC 4.15 R5 step 4), so old and new occurrences pair off exactly and
    /// nothing is owed or forgiven by the move: the old start moved by as many days as the first old occurrence on or after
    /// it moves to its counterpart. When the old start is that occurrence (the usual case) this is the counterpart itself;
    /// when it is not, the start keeps its distance before it, so the reverse move returns it exactly. It is never on or
    /// before the counterpart of the old occurrence before the first, so no new occurrence appears without one. Null when
    /// the change is not a pure move. Only <see cref="ScheduledItemService"/> uses it, and only when the same edit left the
    /// start date alone.
    /// </summary>
    public static DateOnly? StartAfterPureMove(ItemBefore before, ScheduledItem item)
    {
        if (PureMoveOffset(before.Schedule, ScheduleMapping.ToEngine(item)) is null) return null;
        if (before.Schedule.NextOnOrAfter(before.StartDate) is not { } first) return null;
        var map = MapperFor(before, item);
        if (map(first) is not { } counterpart) return null;
        var start = before.StartDate.AddDays(counterpart.DayNumber - first.DayNumber);
        if (PreviousOnOrBefore(before.Schedule, first.AddDays(-1)) is { } prior && map(prior) is { } priorCounterpart && start <= priorCounterpart)
            start = priorCounterpart.AddDays(1);
        return start;
    }

    /// <summary>
    /// How an edit maps an old occurrence to a new one (R5 step 4), decided once per edit from the two schedule definitions
    /// alone, never from today or from real distances between dates.
    /// <list type="bullet">
    /// <item>A pure move (<see cref="PureMoveOffset"/> is defined): the first old occurrence on or after the old start date
    /// is paired with the new occurrence at the nominal offset, and every other old occurrence with the new occurrence the
    /// same number of occurrences away, counted in each schedule.</item>
    /// <item>Otherwise (a change of frequency, or a kind with no nominal offset): an old occurrence maps to the new occurrence
    /// nearest it (the earlier on a tie) only when it is itself the old occurrence nearest that one.</item>
    /// </list>
    /// </summary>
    private static Func<DateOnly, DateOnly?> MapperFor(ItemBefore before, ScheduledItem item)
    {
        var from = before.Schedule;
        var to = ScheduleMapping.ToEngine(item);
        if (PureMoveOffset(from, to) is not { } offset)
            return old => Nearest(to, old) is { } n && Nearest(from, n) == old ? n : null;
        if (from.NextOnOrAfter(before.StartDate) is not { } r || Counterpart(from, to, offset, r) is not { } c) return _ => null;
        return old =>
        {
            if (old >= r) return to.Occurrences(c, DateOnly.MaxValue).Cast<DateOnly?>().ElementAtOrDefault(from.Occurrences(r, old).Count() - 1);
            return StepBack(to, c, from.Occurrences(old, r).Count() - 1);
        };
    }

    /// <summary>
    /// The signed nominal offset from one schedule to another when the change is a pure move, worked out from the two
    /// definitions alone; null when it is not one (the occurrences a year differ) or a kind has no nominal position
    /// (<see cref="MonthlyNthWeekday"/>, <see cref="TwiceMonthly"/>), which then map as a change of frequency.
    /// <list type="bullet">
    /// <item>Every N months on a day (the last day counts as 31): the month difference dm (new month position less old within
    /// the N-month cycle) brought into a half-open interval of N months around zero, then dm x 31 + (new day less old, each
    /// with its offset days). Only the months set the direction: monthly (N = 1) always pairs within the same calendar month.</item>
    /// <item>Every n weeks: the new anchor less the old (each with its offset days), normalised into a half-open period of
    /// 7n days around zero.</item>
    /// </list>
    /// At exactly half a cycle the sign of the raw difference decides. Invariant: PureMoveOffset(a, b) == -PureMoveOffset(b, a)
    /// for every pair, so a move and its reverse compose to nothing.
    /// </summary>
    public static int? PureMoveOffset(Schedule from, Schedule to)
    {
        if (from.OccurrencesPerYear != to.OccurrencesPerYear) return null;
        if (from.Pattern is EveryNWeeks a && to.Pattern is EveryNWeeks b)
            return Normalise(b.Anchor.DayNumber + to.OffsetDays - (a.Anchor.DayNumber + from.OffsetDays), 7 * a.Weeks);
        if (MonthPosition(from) is not { } f || MonthPosition(to) is not { } t || f.Months != t.Months) return null;
        // Months only: the day plays no part in the direction, so a monthly move stays in the same calendar month.
        return Normalise(t.Position - f.Position, f.Months) * 31 + (t.Day + to.OffsetDays) - (f.Day + from.OffsetDays);
    }

    /// <summary>Into (-cycle/2, cycle/2]; at exactly half a cycle, the sign of the raw value.</summary>
    private static int Normalise(int raw, int cycle)
    {
        var r = ((raw % cycle) + cycle) % cycle;
        if (2 * r < cycle) return r;
        if (2 * r > cycle) return r - cycle;
        return raw > 0 ? r : r - cycle;
    }

    /// <summary>A month-based schedule's cycle length in months, month position within it, and day (the last day as 31).</summary>
    private static (int Months, int Position, int Day)? MonthPosition(Schedule s) => s.Pattern switch
    {
        MonthlyOnDay m => (m.EveryMonths, Position(m.AnchorMonth, m.EveryMonths), m.Day),
        MonthlyLastDay m => (m.EveryMonths, Position(m.AnchorMonth, m.EveryMonths), 31),
        _ => null,
    };

    private static int Position(YearMonth? anchor, int months) =>
        anchor is { } a ? (((a.Year * 12 + a.Month - 1) % months) + months) % months : 0;

    /// <summary>
    /// The new occurrence at the nominal offset from the old occurrence <paramref name="old"/>: its base date (before offset
    /// days and the weekend rule) is found, moved by the offset (whole months and a day for a month-based schedule, days
    /// for a weekly one), and the new schedule's occurrence for that base is taken (the weekend rule moves it at most two days).
    /// </summary>
    private static DateOnly? Counterpart(Schedule from, Schedule to, int offset, DateOnly old)
    {
        DateOnly target;
        if (from.Pattern is EveryNWeeks a)
        {
            var period = 7 * a.Weeks;
            var near = old.DayNumber - from.OffsetDays;
            var k = (int)Math.Round((near - a.Anchor.DayNumber) / (double)period, MidpointRounding.AwayFromZero);
            target = DateOnly.FromDayNumber(a.Anchor.DayNumber + k * period + from.OffsetDays + offset);
        }
        else
        {
            var f = MonthPosition(from)!.Value;
            var t = MonthPosition(to)!.Value;
            var guess = YearMonth.From(old.AddDays(-from.OffsetDays));
            YearMonth? baseMonth = null;
            foreach (var m in new[] { guess.AddMonths(-1), guess, guess.AddMonths(1) })
            {
                var effective = Clamp(m, f.Day).AddDays(from.OffsetDays);
                if (from.Occurrences(effective.AddDays(-2), effective.AddDays(2)).Contains(old)) { baseMonth = m; break; }
            }
            if (baseMonth is not { } month) return null;
            var dayShift = (t.Day + to.OffsetDays) - (f.Day + from.OffsetDays);
            target = Clamp(month.AddMonths((offset - dayShift) / 31), t.Day).AddDays(to.OffsetDays);
        }
        return to.Occurrences(target.AddDays(-2), target.AddDays(2)).Cast<DateOnly?>().FirstOrDefault();
    }

    private static DateOnly Clamp(YearMonth month, int day) => new(month.Year, month.Month, Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)));

    /// <summary>The occurrence <paramref name="steps"/> occurrences before <paramref name="from"/> (itself an occurrence), or null.</summary>
    private static DateOnly? StepBack(Schedule schedule, DateOnly from, int steps)
    {
        for (var span = 64L * (steps + 1); ; span *= 4)
        {
            var low = from.DayNumber - span <= DateBounds.Min.DayNumber ? DateBounds.Min : from.AddDays((int)-span);
            if (low > from) return null;
            var dates = schedule.Occurrences(low, from).ToList();
            if (dates.Count > steps) return dates[dates.Count - 1 - steps];
            if (low == DateBounds.Min) return null;
        }
    }

    /// <summary>The schedule's date nearest <paramref name="date"/>, counting every date it falls on, the earlier on a tie.</summary>
    private static DateOnly? Nearest(Schedule schedule, DateOnly date)
    {
        var after = schedule.NextOnOrAfter(date);
        var before = PreviousOnOrBefore(schedule, date);
        if (before is not { } b) return after;
        if (after is not { } a) return b;
        return a.DayNumber - date.DayNumber < date.DayNumber - b.DayNumber ? a : b;
    }

    /// <summary>The last date the schedule falls on that is on or before the date, looking back up to the earliest bound.</summary>
    private static DateOnly? PreviousOnOrBefore(Schedule schedule, DateOnly date)
    {
        for (var span = 64; ; span *= 4)
        {
            var from = date.DayNumber - span <= DateBounds.Min.DayNumber ? DateBounds.Min : date.AddDays(-span);
            if (from > date) return null;
            DateOnly? last = null;
            foreach (var d in schedule.Occurrences(from, date)) last = d;
            if (last is not null || from == DateBounds.Min) return last;
        }
    }

    /// <summary>
    /// The automatic choice for a row (R2 to R4): among every active item it fits, by amount and (for a pay) name, each
    /// with the occurrence R3 gives, the one with the smallest amount difference, then the occurrence nearest the row's
    /// date, then the later occurrence, then the lowest item id.
    /// </summary>
    private async Task<(ScheduledItem Item, DateOnly Date)?> AutoMatchAsync(Transaction row, AccountGroup group, bool isSplit, Guid? except)
    {
        (ScheduledItem Item, DateOnly Date, long Difference)? best = null;
        foreach (var item in (await ItemsAsync()).Where(i => i.IsActive && i.Id != except))
        {
            if (!Fits(row, item, group, isSplit) || !AmountFits(row, item) || !await NameMatchesAsync(row, item)) continue;
            if (Occurrence(row, item, await LinkedDatesAsync(item.Id, row)) is not { } date) continue;
            var difference = Math.Abs(RowSize(row, item) - item.AmountCents);
            if (best is not { } b || Better((item, date, difference), b, row.Date)) best = (item, date, difference);
        }
        return best is { } chosen ? (chosen.Item, chosen.Date) : null;
    }

    private static bool Better((ScheduledItem Item, DateOnly Date, long Difference) x, (ScheduledItem Item, DateOnly Date, long Difference) y, DateOnly d)
    {
        if (x.Difference != y.Difference) return x.Difference < y.Difference;
        int dx = Math.Abs(x.Date.DayNumber - d.DayNumber), dy = Math.Abs(y.Date.DayNumber - d.DayNumber);
        if (dx != dy) return dx < dy;
        if (x.Date != y.Date) return x.Date > y.Date;
        return x.Item.Id.CompareTo(y.Item.Id) < 0;
    }

    /// <summary>
    /// The occurrence R3 gives a row dated d on an item starting s. A bill: the earliest unsettled occurrence from
    /// max(s, d - 25) to d + 10; with none, the earliest from max(s, d - 100) to d - 26. A pay: the unsettled
    /// occurrence from max(s, d - 25) to d + 10 nearest d, the later on a tie.
    /// </summary>
    private static DateOnly? Occurrence(Transaction row, ScheduledItem item, HashSet<DateOnly> linked)
    {
        var schedule = ScheduleMapping.ToEngine(item);
        var d = row.Date;
        var window = Unsettled(schedule, item, d.AddDays(-DaysAfterDue), d.AddDays(DaysBeforeDue), linked);
        if (item.Kind == ScheduledKind.Pay)
            return window.Count == 0 ? null
                : window.OrderBy(o => Math.Abs(o.DayNumber - d.DayNumber)).ThenByDescending(o => o).First();
        if (window.Count > 0) return window[0];
        var fallBack = Unsettled(schedule, item, d.AddDays(-FallBackDays), d.AddDays(-(DaysAfterDue + 1)), linked);
        return fallBack.Count > 0 ? fallBack[0] : null;
    }

    private static List<DateOnly> Unsettled(Schedule schedule, ScheduledItem item, DateOnly from, DateOnly to, HashSet<DateOnly> linked)
    {
        var low = ScheduledRules.ClipToStart(item, from);
        return low > to ? [] : schedule.Occurrences(low, to).Where(o => !linked.Contains(o)).ToList();
    }

    private enum LinkProblem { None, DoesNotFit, NotAnOccurrence, Taken }

    /// <summary>
    /// The one check made before a row is linked to an occurrence, by hand or by a restore: the row fits the item, the date
    /// is one of its occurrences on or after its start date (or, when <paramref name="keepsEarlier"/>, a date before the start
    /// date, as a kept link may be), and no other row, stored or in this unit of work, settles that occurrence.
    /// </summary>
    private async Task<LinkProblem> CheckLinkAsync(Transaction row, ScheduledItem item, DateOnly date, bool isSplit, bool keepsEarlier)
    {
        if (!Fits(row, item, await GroupOfAsync(row.AccountId), isSplit)) return LinkProblem.DoesNotFit;
        if (!ScheduledRules.IsLinkableDate(item, date, keepsEarlier)) return LinkProblem.NotAnOccurrence;
        if ((await LinkedDatesAsync(item.Id, row)).Contains(date)) return LinkProblem.Taken;
        return LinkProblem.None;
    }

    /// <summary>
    /// Whether the row has the shape that can settle the item: a bill takes money out of its category; a pay takes
    /// money in that is income or uncategorised, on the pay's account, or for a pay with no account on a cash account.
    /// Splits, split lines and starting balances never settle anything. A transfer settles a bill only through the
    /// leg that carries the bill's category (only the cash side of a transfer with a loan or tracking account carries
    /// one, so a loan repayment settles the loan's bill); a transfer never settles a pay.
    /// </summary>
    /// <param name="rowAccountGroup">The group of the row's account.</param>
    public static bool Fits(Transaction row, ScheduledItem item, AccountGroup rowAccountGroup, bool isSplit = false)
    {
        if (isSplit || row.IsStartingBalance || row.SplitParentId is not null) return false;
        if (item.Kind == ScheduledKind.Bill) return row.AmountCents < 0 && row.CategoryId is not null && row.CategoryId == item.CategoryId;
        if (row.IsTransfer || row.AmountCents <= 0 || !(row.IsIncome || row.CategoryId is null)) return false;
        return item.AccountId is Guid accountId ? accountId == row.AccountId : rowAccountGroup == AccountGroup.Cash;
    }

    /// <summary>
    /// R2: an automatic link needs the row's amount between half and double the item's, both ends included. With a the
    /// item's amount and r the row's size, a = 0 takes anything; otherwise r &gt;= a - a / 2 (so the half rounds up to the
    /// cent) and r - a &lt;= a. The row's amount is never multiplied, so the arithmetic cannot overflow.
    /// </summary>
    public static bool AmountFits(Transaction row, ScheduledItem item)
    {
        if (row.AmountCents == long.MinValue) return false;
        long a = item.AmountCents;
        if (a == 0) return true;
        long r = RowSize(row, item);
        return r >= a - a / 2 && r - a <= a;
    }

    /// <summary>The size of the row's amount as the item sees it: money out for a bill, money in for a pay.</summary>
    private static long RowSize(Transaction row, ScheduledItem item) =>
        item.Kind == ScheduledKind.Bill ? -row.AmountCents : row.AmountCents;

    /// <summary>True if the transaction date is in the due date's window: <see cref="DaysBeforeDue"/> days before to <see cref="DaysAfterDue"/> days after.</summary>
    public static bool InWindow(DateOnly transactionDate, DateOnly dueDate) =>
        transactionDate >= dueDate.AddDays(-DaysBeforeDue) && transactionDate <= dueDate.AddDays(DaysAfterDue);

    /// <summary>
    /// R4: automatic matching of a pay also needs the pay's name, as a consecutive run of whole words, in the memo or in
    /// one of the payee's names: the name shown or any other name it answers to (SPEC 4.12), so a merged-away name still
    /// matches. A pay name with no words never matches. A bill needs nothing more.
    /// </summary>
    private async Task<bool> NameMatchesAsync(Transaction row, ScheduledItem item)
    {
        if (item.Kind == ScheduledKind.Bill) return true;
        var name = Words(item.Name);
        if (name.Length == 0) return false;
        if (HasRun(Words(row.Memo), name)) return true;
        if (row.PayeeId is not Guid payeeId) return false;
        return (await PayeeNamesAsync(payeeId)).Any(n => HasRun(Words(n), name));
    }

    /// <summary>The text's words: split at every character that is not a letter or digit, empty pieces dropped, upper-cased.</summary>
    public static string[] Words(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var words = new List<string>();
        int start = -1;
        for (int i = 0; i <= text.Length; i++)
        {
            var inWord = i < text.Length && char.IsLetterOrDigit(text[i]);
            if (inWord && start < 0) start = i;
            else if (!inWord && start >= 0)
            {
                words.Add(text[start..i].ToUpperInvariant());
                start = -1;
            }
        }
        return [.. words];
    }

    /// <summary>True if <paramref name="run"/> appears in <paramref name="words"/> as consecutive whole words.</summary>
    public static bool HasRun(string[] words, string[] run)
    {
        if (run.Length == 0) return false;
        for (int i = 0; i + run.Length <= words.Length; i++)
        {
            int j = 0;
            while (j < run.Length && string.Equals(words[i + j], run[j], StringComparison.Ordinal)) j++;
            if (j == run.Length) return true;
        }
        return false;
    }

    /// <summary>Every name of a payee as the unit of work now stands: the name shown, and every name stored, added or moved here, not removed.</summary>
    private async Task<List<string>> PayeeNamesAsync(Guid payeeId)
    {
        // Loaded once per payee: the names are tracked from then on, so rows added or moved here are seen without asking again.
        if (_namesLoaded.Add(payeeId)) await db.Set<PayeeName>().Where(n => n.PayeeId == payeeId).LoadAsync();
        var names = db.Set<PayeeName>().Local
            .Where(n => n.PayeeId == payeeId && db.Entry(n).State != EntityState.Deleted)
            .Select(n => n.Name)
            .ToList();
        if (await db.Set<Payee>().FindAsync(payeeId) is { } payee) names.Add(payee.Name);
        return names;
    }

    /// <summary>
    /// Occurrences other transactions already settle, including links made earlier in this unit of work (an
    /// import batch, a re-fit), so two rows never settle the same occurrence automatically.
    /// </summary>
    private async Task<HashSet<DateOnly>> LinkedDatesAsync(Guid itemId, Transaction except)
    {
        // A tracking query returns rows already in the unit of work as they stand now, not as stored.
        var stored = await db.Set<Transaction>().Where(t => t.ScheduledItemId == itemId).ToListAsync();
        return stored.Concat(db.Set<Transaction>().Local)
            .Where(t => !ReferenceEquals(t, except) && t.ScheduledItemId == itemId && t.ScheduledDate is not null)
            .Where(t => db.Entry(t).State != EntityState.Deleted)
            .Select(t => t.ScheduledDate!.Value)
            .ToHashSet();
    }

    private async Task<List<ScheduledItem>> ItemsAsync() =>
        _items ??= await db.Set<ScheduledItem>().AsNoTracking().ToListAsync();

    /// <summary>A re-fit matches against the edited, tracked item, never the cached copy with the same id.</summary>
    private async Task UseEditedAsync(ScheduledItem item)
    {
        var items = await ItemsAsync();
        items.RemoveAll(i => i.Id == item.Id);
        items.Add(item);
    }

    /// <summary>The group of an account: added in this unit of work, or stored (loaded once; a group changes only while an account has no rows).</summary>
    private async Task<AccountGroup> GroupOfAsync(Guid accountId)
    {
        if (db.Set<Account>().Local.FirstOrDefault(a => a.Id == accountId) is { } local) return local.Group;
        _groups ??= await db.Set<Account>().AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Group);
        return _groups.TryGetValue(accountId, out var group) ? group : AccountGroup.Tracking;
    }
}
