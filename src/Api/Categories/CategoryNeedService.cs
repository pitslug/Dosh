using System.Globalization;
using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Scheduled;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Categories;

/// <summary>What a category's need is, in the need window's words. <c>byDate</c> is a need by a date (a bill in code).</summary>
public enum NeedChoice { None, Weekly, Fortnightly, Monthly, ByDate }

/// <summary>
/// How a need by a date repeats in a write: <c>months</c> (monthly on a day, every N months), <c>once</c> (a one-off: one
/// date, saved for from a month; owner, 6 December 2026), the two patterns the window builds, or <c>keep</c> (whatever is
/// stored, kept exactly).
/// </summary>
public enum NeedRepeat { Months, Keep, Once }

/// <summary>
/// The need by a date in a write. Only <see cref="Repeat"/> <c>months</c> reads the months and the day; <c>months</c> and
/// <c>once</c> read the date, and only <c>once</c> reads <see cref="SaveFrom"/>, the month saving starts (yyyy-MM).
/// </summary>
public sealed record NeedByDateInput(Guid? ScheduledItemId, DateOnly? NextDue, NeedRepeat? Repeat, int? EveryMonths, int? DayOfMonth, bool? IsActive,
    string? SaveFrom = null);

/// <summary>
/// The body of <c>PUT /categories/{id}/need</c> and its preview: the same shape as the read, whose read-only fields
/// (<c>byDate.stored</c>, <c>loan</c>) are ignored. A null body means <c>none</c>.
/// </summary>
/// <param name="Revision">The read's stamp of what was stored (<see cref="CategoryNeedView.Revision"/>). When sent and no longer the
/// stamp of what is stored, the write is refused (<c>need_changed</c>); left out, the write is judged without it.</param>
public sealed record NeedInput(NeedChoice? Kind, long? AmountCents, NeedMode? Mode, CategoryPriority? Priority, NeedByDateInput? ByDate, string? Revision = null);

/// <summary>The stored repeat, read only: whether the window offers it, and its rule and offset.</summary>
/// <param name="Offered">False when the window cannot show the pattern (weeks, last day, an nth weekday, twice monthly, or a
/// number of months beyond 120); <see cref="Words"/> then describes it.</param>
/// <param name="WeekendRule">The stored weekend rule, or null when there is none.</param>
/// <param name="DaysAfter">The stored offset in days (before when negative).</param>
public sealed record NeedStoredRepeat(bool Offered, string? Words, WeekendRule? WeekendRule, int DaysAfter);

/// <param name="Ended">Read only: true when the schedule has no date left on or before 2999-12-31; <see cref="NextDue"/> is then its start date.</param>
/// <param name="BaseDue">Read only: the schedule's own date of the occurrence <see cref="NextDue"/> is, before a weekend rule or
/// an offset moved it (a month-end clamp is part of the pattern). Equal to <see cref="NextDue"/> with neither, and when ended.</param>
/// <param name="SaveFrom">For a one-off (<see cref="NeedRepeat.Once"/>), the month saving starts (yyyy-MM); null for a need that
/// repeats. A one-off reads its date as <see cref="NextDue"/> even once it has passed (<see cref="Ended"/> is then true).</param>
public sealed record NeedByDateView(Guid ScheduledItemId, DateOnly NextDue, NeedRepeat Repeat, int? EveryMonths, int? DayOfMonth, bool IsActive, NeedStoredRepeat Stored, bool Ended,
    DateOnly BaseDue, string? SaveFrom = null);

/// <summary>
/// What the window's loan warnings need: whether the category is a loan's repayment, the loan's terms, and whether its need
/// by a date still follows them, judged as <c>LoanRepaymentBill.SyncAsync</c> judges: <see cref="AmountFollows"/> while its
/// amount is the repayment, <see cref="ScheduleFollows"/> while its schedule is the plain schedule of the loan's frequency
/// counted from its start. <see cref="FollowsLoan"/> is both. All false, and the terms null, when it is not a repayment or
/// shows no need by a date.
/// </summary>
public sealed record NeedLoanView(bool IsRepayment, bool FollowsLoan, long? RepaymentCents, LoanFrequency? Frequency, bool AmountFollows, bool ScheduleFollows);

/// <summary>A category's need, read and written as one (docs/SPEC.md 4.9).</summary>
/// <param name="MayHold">Read only: false when the category may hold no need but <c>none</c>; <see cref="MayHoldCode"/> is then the
/// <c>code</c> a write of any other kind would be refused with.</param>
/// <param name="MayHoldDetail">Read only: the words of that refusal, from the code that builds it; null when <see cref="MayHold"/>.</param>
/// <param name="Revision">A stamp of the stored need and its schedule (<see cref="NeedStamp"/>), from their content only, never an id;
/// the PUT echoes it.</param>
/// <param name="Unreadable">Read only: true when what is stored for the category holds a word the app does not know
/// (<see cref="StoredShapes"/>); the read then says <c>none</c> and setting the need again replaces it.</param>
/// <param name="SaveFromDefault">Read only: today's month (yyyy-MM, by the server's clock), the month a new one-off saves from and
/// the earliest a new or changed save-from month may be, so the window and the write agree on "this month".</param>
public sealed record CategoryNeedView(NeedChoice Kind, long AmountCents, NeedMode Mode, CategoryPriority Priority, NeedByDateView? ByDate, NeedLoanView Loan,
    bool MayHold, string? MayHoldCode, string? MayHoldDetail, string Revision, bool Unreadable, string? SaveFromDefault = null);

public sealed record NeedPreviewSchedule(int EveryMonths, int DayOfMonth);

/// <summary>
/// How the need by a date a write would store repeats, in the read's terms, so the window says it back without composing:
/// <see cref="EveryMonths"/> and <see cref="DayOfMonth"/> for a pattern the window offers (monthly on a day, every 1 to 120
/// months), <see cref="SaveFrom"/> for a one-off (the month saving starts, yyyy-MM; null for a need that repeats), otherwise
/// <see cref="Words"/> (<see cref="CategoryNeedService.Words"/>); and the weekend rule (null for none) and offset in days
/// (before when negative) it keeps.
/// </summary>
public sealed record NeedPreviewRepeat(int? EveryMonths, int? DayOfMonth, string? Words, WeekendRule? WeekendRule, int DaysAfter, string? SaveFrom = null);

/// <summary>What a write would store, worked out by the write's own code without saving.</summary>
/// <param name="CoversLoan">On a loan's payment category whose loan has terms: whether the need the write would store asks for at
/// least the loan's yearly repayments over a year (<see cref="NeedCover"/>); null on any other category.</param>
/// <param name="AmountCents">The amount the write would store (0 for <c>none</c>).</param>
/// <param name="Repeats">How the need by a date it would store repeats; null when it would store none. With <see cref="AmountCents"/>
/// and <see cref="NextDates"/>, everything the window's sentence says.</param>
public sealed record NeedPreview(IReadOnlyList<DateOnly> NextDates, NeedPreviewSchedule? Schedule, bool Rebuilds, bool DropsWeekendRule, bool DropsDaysAfter,
    bool? CoversLoan, long AmountCents, NeedPreviewRepeat? Repeats);

/// <summary>
/// The one read and the one write of a category's need (docs/SPEC.md 4.9, "A category's need"). The write sets the need to
/// exactly what the body says, in one serialisable transaction and one save: a <see cref="Need"/> row for an amount, a need
/// by a date updated in place, or nothing, and the priority when sent. A date the read sent that comes back unchanged is
/// never a schedule change (the echo rule).
/// </summary>
public sealed class CategoryNeedService(AppDbContext db, TimeProvider clock)
{
    /// <summary>The refusal of an amount above <c>ImportPlanner.MaxCents</c>, for a need and for a scheduled item alike.</summary>
    public const string AmountTooLarge = "The amount is larger than the app can hold.";

    /// <summary>How many dates the preview lists.</summary>
    public const int PreviewDates = 4;

    public async Task<CategoryNeedView> GetAsync(Guid id)
    {
        var category = await FindAsync(id);
        var stored = await db.Set<Need>().AsNoTracking().FirstOrDefaultAsync(n => n.CategoryId == id);
        // A Need row the app cannot read is as if absent beside a need by a date (OneNeed.ShownByCategory), as in every read.
        var bill = stored is null || !StoredShapes.IsReadable(stored) ? await OneNeed.BillAsync(db, id) : null;
        var row = ShownRow(stored, bill);
        // Unreadable is judged on what the read would show: the Need row, else the need by a date, and only with neither on
        // anything else stored for the category (an item whose kind is unknown is no need by a date the read can find).
        var unreadable = row is not null ? !StoredShapes.IsReadable(row)
            : bill is not null ? !StoredShapes.IsReadable(bill)
            : (await db.Set<ScheduledItem>().AsNoTracking().Where(s => s.CategoryId == id).ToListAsync()).Any(s => !StoredShapes.IsReadable(s));
        return await ViewAsync(category, row, bill, unreadable);
    }

    /// <summary>
    /// The <see cref="Need"/> row the read shows, given the category's need by a date as <see cref="OneNeed.ShownByCategory"/>
    /// finds it: a readable row always (it wins), an unreadable one only with no need by a date (to say it could not be read).
    /// The read's view and the write's stamp both come from it, so an unedited Save is never judged stale.
    /// </summary>
    private static Need? ShownRow(Need? row, ScheduledItem? bill) =>
        row is not null && (StoredShapes.IsReadable(row) || bill is null) ? row : null;

    public async Task<CategoryNeedView> PutAsync(Guid id, NeedInput? input)
    {
        await OneNeed.SerialisableAsync(db, async () =>
        {
            // On a loan's payment category the next repayment changes holder with the need by a date (OneNeed.KeepOneLoanDate).
            var loanDate = await OneNeed.HoldLoanDateAsync(db, id);
            await ApplyAsync(id, input);
            await loanDate.SettleAsync(db, clock.Today());
            await db.SaveChangesAsync();
            return true;
        });
        return await GetAsync(id);
    }

    /// <summary>Runs the write's own code and saves nothing: every change it made to the unit of work is dropped.</summary>
    public async Task<NeedPreview> PreviewAsync(Guid id, NeedInput? input)
    {
        try
        {
            var applied = await ApplyAsync(id, input);
            var covers = await CoversLoanAsync(id, Read(input), applied.Bill);
            var amount = Read(input).AmountCents;
            if (applied.Bill is not { } bill) return new NeedPreview([], null, false, false, false, covers, amount, null);
            var dates = ScheduledRules.StillToCome(bill, clock.Today(), DateBounds.Max).Take(PreviewDates).ToList();
            var schedule = IsMonths(bill) ? new NeedPreviewSchedule(bill.EveryN!.Value, bill.DayOfMonth!.Value) : null;
            return new NeedPreview(dates, schedule, applied.Rebuilt, applied.DropsWeekendRule, applied.DropsDaysAfter, covers, bill.AmountCents, RepeatOf(bill));
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private sealed record Applied(ScheduledItem? Bill, bool Rebuilt, bool DropsWeekendRule, bool DropsDaysAfter);

    /// <summary>The body as read and bounded; the rules about the category come after it. A null mode is one left out, which the category's priority decides.</summary>
    private sealed record Wanted(NeedChoice Kind, long AmountCents, NeedMode? Mode, CategoryPriority? Priority, NeedByDateInput? ByDate,
        NeedRepeat Repeat = NeedRepeat.Keep, DateOnly NextDue = default, int EveryMonths = 0, int? DayOfMonth = null, bool IsActive = true,
        YearMonth? SaveFrom = null);

    /// <summary>
    /// Sets the category's need to what the body says, in the unit of work only. The body is read and bounded first (400s),
    /// then the category's rules (409s), so nothing is changed by a refusal.
    /// </summary>
    private async Task<Applied> ApplyAsync(Guid id, NeedInput? input)
    {
        var category = await FindAsync(id);
        var wanted = Read(input);
        var row = await db.Set<Need>().FirstOrDefaultAsync(n => n.CategoryId == id);
        var bill = await OneNeed.BillForWriteAsync(db, id);
        // A window read before another change sends the stamp of what it read: whatever this body says, it was decided on
        // a need that is no longer the stored one.
        if (input?.Revision is { } read && read != NeedStamp.Of(ShownRow(row, bill), bill, category.Priority))
            throw Stale($"{category.Name}'s need was changed after this window read it.", OneNeed.ChangedCode);
        if (wanted.Kind != NeedChoice.None) await OneNeed.RequireCanTakeAsync(db, category, wanted.Kind == NeedChoice.ByDate);
        // Judged on what this write leaves: the priority sent, or the stored one, with the need as wanted (docs/SPEC.md 4.46).
        var priorityAfter = wanted.Priority ?? category.Priority;
        var mode = wanted.Mode ?? (wanted.Kind == NeedChoice.ByDate ? NeedMode.TopUp : SavingsRule.DefaultMode(priorityAfter));
        if (SavingsRule.Refusal(priorityAfter, category.Kind, wanted.Kind == NeedChoice.ByDate, wanted.Kind == NeedChoice.None ? null : mode, wanted.AmountCents) is { } notSavings)
            throw Invalid(notSavings);
        // Setting the need again replaces anything stored for the category that holds a word the app does not know.
        foreach (var odd in (await db.Set<ScheduledItem>().Where(s => s.CategoryId == id).ToListAsync()).Where(s => !StoredShapes.IsReadable(s) && !ReferenceEquals(s, bill)))
            db.Remove(odd);

        var applied = new Applied(null, false, false, false);
        switch (wanted.Kind)
        {
            case NeedChoice.None:
                if (row is not null) db.Remove(row);
                if (bill is not null) db.Remove(bill);
                break;
            case NeedChoice.ByDate:
                applied = SetByDate(category, bill, wanted, mode);
                if (row is not null) db.Remove(row);
                // The one shape rule of a one-off, shared with the scheduled-items door (never on a loan's repayment).
                if (await ScheduledRules.OneOffRefusalAsync(db, applied.Bill!) is { } oneOff) throw Invalid(oneOff);
                break;
            default:
                if (bill is not null) db.Remove(bill);
                if (row is null)
                {
                    row = new Need { CategoryId = id };
                    db.Add(row);
                }
                row.Kind = wanted.Kind switch
                {
                    NeedChoice.Weekly => NeedKind.Weekly,
                    NeedChoice.Fortnightly => NeedKind.Fortnightly,
                    _ => NeedKind.Monthly,
                };
                row.AmountCents = wanted.AmountCents;
                row.Mode = mode;
                break;
        }
        category.Priority = priorityAfter;
        return applied;
    }

    /// <summary>
    /// Creates or updates in place the category's need by a date. <c>keep</c> keeps the whole stored schedule, start date,
    /// weekend rule and offset. <c>months</c> keeps them too when the months and day are the stored schedule's and the date is
    /// one of its dates on or after its start (the echo rule); otherwise the schedule is rebuilt from the date: monthly on the
    /// day, every N months from the date's month, starting on the date, with no weekend rule and no offset.
    /// </summary>
    private Applied SetByDate(Category category, ScheduledItem? bill, Wanted wanted, NeedMode mode)
    {
        var sent = wanted.ByDate!.ScheduledItemId;
        if (sent is Guid named && named != bill?.Id) throw Stale($"There is no need by a date with id {named} on {category.Name}.");
        if (wanted.Repeat == NeedRepeat.Keep && bill is null) throw Stale($"{category.Name} has no need by a date to keep.");
        if (wanted.Repeat == NeedRepeat.Keep && sent is null)
            throw Stale($"Keeping {category.Name}'s need by a date needs the id it was read with.");
        if (wanted.Repeat == NeedRepeat.Keep && bill is not null && !StoredShapes.IsReadable(bill))
            throw Stale($"{category.Name}'s need by a date could not be read, so it cannot be kept. Set it again.");

        if (bill is null)
        {
            bill = new ScheduledItem { Kind = ScheduledKind.Bill, Name = category.Name, CategoryId = category.Id };
            db.Add(bill);
        }
        bill.AmountCents = wanted.AmountCents;
        bill.Mode = mode;
        bill.SetActiveByOwner(wanted.IsActive);
        if (wanted.Repeat == NeedRepeat.Once) return SetOnce(bill, wanted);
        if (wanted.Repeat == NeedRepeat.Keep || IsEcho(bill, wanted, clock.Today())) return new Applied(bill, false, false, false);

        // Only a rebuild derives the day from the date, when it was left out. A day sent is the date's own, or a later day
        // the date's month cuts short (the 31st on 30 April); checked only here, since an echo of a schedule with no date
        // left sends its start date, which need not fall on its day.
        var day = wanted.DayOfMonth ?? wanted.NextDue.Day;
        var monthEnd = wanted.NextDue.Day == DateTime.DaysInMonth(wanted.NextDue.Year, wanted.NextDue.Month);
        if (day != wanted.NextDue.Day && !(monthEnd && day > wanted.NextDue.Day))
            throw Invalid($"The day must be the day of the date chosen ({wanted.NextDue.Day}), or leave it out.");
        // What a rebuild drops is said only of a schedule that could be read: an unknown rule is no rule to speak of.
        var readable = StoredShapes.IsReadable(bill);
        var dropsRule = readable && bill.WeekendRule != WeekendRule.None;
        var dropsOffset = readable && bill.OffsetDays != 0;
        ScheduleMapping.Apply(bill, new ScheduleDto(SchedulePatternKind.MonthlyOnDay, wanted.NextDue, wanted.EveryMonths, day, null, null, null, 0, WeekendRule.None));
        bill.StartDate = wanted.NextDue;
        // The schedule is built from the date, so its first date is the date; anything else is refused, never stored.
        if (ScheduleMapping.TryToEngine(bill)?.NextOnOrAfter(wanted.NextDue) != wanted.NextDue)
            throw Invalid($"The date chosen ({wanted.NextDue.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}) does not fall on day {day} every {wanted.EveryMonths} months.");
        return new Applied(bill, true, dropsRule, dropsOffset);
    }

    /// <summary>
    /// A one-off (docs/SPEC.md 4.9): its date held as sent, as its start date, no weekend rule and no offset, and the save-from
    /// month stored as its first day. The same date as a stored one-off is the echo: the schedule is kept (a date that has
    /// passed included) and only the save-from month is set. Any other date must be today or later.
    /// </summary>
    private Applied SetOnce(ScheduledItem bill, Wanted wanted)
    {
        var saveFrom = wanted.SaveFrom!.Value.First;
        // A new or changed save-from month is this month or later; a stored one-off keeps the month it has.
        var early = wanted.SaveFrom.Value < YearMonth.From(clock.Today());
        var readable = StoredShapes.IsReadable(bill);
        if (readable && bill.Pattern == SchedulePatternKind.Once && bill.Anchor == wanted.NextDue)
        {
            // Compared as months: a stored month not on its first day (hand data) is still the month the read sent.
            if (early && (bill.SaveFrom is not { } stored || YearMonth.From(stored) != wanted.SaveFrom.Value)) throw Invalid(ScheduledRules.SaveFromBeforeThisMonth);
            bill.SaveFrom = saveFrom;
            return new Applied(bill, false, false, false);
        }
        if (wanted.NextDue < clock.Today())
            throw Invalid("The date must be today or later: a need that does not repeat cannot be set up for a day that has passed.");
        if (early) throw Invalid(ScheduledRules.SaveFromBeforeThisMonth);
        var dropsRule = readable && bill.WeekendRule != WeekendRule.None;
        var dropsOffset = readable && bill.OffsetDays != 0;
        ScheduleMapping.Apply(bill, new ScheduleDto(SchedulePatternKind.Once, wanted.NextDue, null, null, null, null, null, 0, WeekendRule.None));
        bill.StartDate = wanted.NextDue;
        bill.SaveFrom = saveFrom;
        return new Applied(bill, true, dropsRule, dropsOffset);
    }

    /// <summary>
    /// The echo rule: the date is one the read would send. The stored schedule is what the read reports as months, with the
    /// same months and day, and the date is one of its dates on or after its start and no later than the date the read
    /// gives now (so a date read before midnight and sent after it still echoes, and a later date of the same schedule is a
    /// real change). For a schedule with no date left, the read sends its start date, and that is the echo. A day left out
    /// means the stored day: it is compared only when sent, and the occurrence test ties the date to the stored day.
    /// </summary>
    private static bool IsEcho(ScheduledItem bill, Wanted wanted, DateOnly today)
    {
        // What is stored cannot be read, so nothing echoes it: setting the need again rebuilds it.
        if (!StoredShapes.IsReadable(bill) || !IsMonths(bill) || bill.EveryN != wanted.EveryMonths) return false;
        if (wanted.DayOfMonth is { } sent && sent != bill.DayOfMonth) return false;
        return ReadNextDue(bill, today) is { } read
            ? wanted.NextDue <= read && ScheduledRules.IsOccurrence(bill, wanted.NextDue)
            : wanted.NextDue == bill.StartDate;
    }

    /// <summary>
    /// The date the read sends: the first occurrence on or after the later of today and the start date, searched no further
    /// than the end of <see cref="DateBounds"/>; null when the schedule has no date left in them.
    /// </summary>
    private static DateOnly? ReadNextDue(ScheduledItem bill, DateOnly today)
    {
        var from = ScheduledRules.ClipToStart(bill, today);
        return from > DateBounds.Max ? null : ScheduleMapping.TryToEngine(bill)?.Occurrences(from, DateBounds.Max).Cast<DateOnly?>().FirstOrDefault();
    }

    /// <summary>True for the only pattern the window builds: monthly on a day, every 1 to 120 months, no weekend rule, no offset.</summary>
    private static bool IsMonths(ScheduledItem bill) =>
        bill.Pattern == SchedulePatternKind.MonthlyOnDay && bill.DayOfMonth is not null && bill.EveryN is >= 1 and <= ScheduleMapping.MaxEveryNMonths
        && bill.WeekendRule == WeekendRule.None && bill.OffsetDays == 0;

    private static Wanted Read(NeedInput? input)
    {
        if (input is null) return new Wanted(NeedChoice.None, 0, NeedMode.TopUp, null, null);
        // Words are read by the JSON options (EnumWordsConverter); these checks guard a caller that is not an HTTP body.
        if (input.Priority is { } priority && !Enum.IsDefined(priority)) throw Invalid("Choose a priority: critical, important, flexible, savings or criticalSavings.");
        var kind = input.Kind ?? throw Invalid(ChooseKind);
        if (!Enum.IsDefined(kind)) throw Invalid(ChooseKind);
        if (kind == NeedChoice.None) return new Wanted(kind, 0, NeedMode.TopUp, input.Priority, null);

        var mode = input.Mode;
        if (mode is not (null or NeedMode.TopUp or NeedMode.SetAside)) throw Invalid("Choose whether to top up to the amount or set it aside every time.");
        var amount = input.AmountCents ?? throw Invalid("Enter an amount.");
        if (amount < 0) throw Invalid("The amount cannot be negative.");
        // Bounded as allocations and moves are, so one absurd figure cannot make the engine's checked arithmetic throw on every read.
        if (amount > Import.ImportPlanner.MaxCents) throw Invalid(AmountTooLarge);
        if (kind != NeedChoice.ByDate) return new Wanted(kind, amount, mode, input.Priority, null);

        var byDate = input.ByDate ?? throw Invalid("Choose the date it is next due and how often it repeats.");
        var repeat = byDate.Repeat ?? throw Invalid(ChooseRepeat);
        if (!Enum.IsDefined(repeat)) throw Invalid(ChooseRepeat);
        var active = byDate.IsActive ?? true;
        // Keep reads nothing about the schedule and runs no bounds on what is stored.
        if (repeat == NeedRepeat.Keep) return new Wanted(kind, amount, mode, input.Priority, byDate, repeat, IsActive: active);

        var nextDue = byDate.NextDue ?? throw Invalid("Choose the date it is next due.");
        if (nextDue < DateBounds.Min || nextDue > DateBounds.Max)
            throw Invalid($"The date must be between {DateBounds.Min.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} and {DateBounds.Max.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}.");
        if (repeat == NeedRepeat.Once)
        {
            // A one-off reads the month saving starts, and no months or day.
            if (!YearMonth.TryParse(byDate.SaveFrom, out var saveFrom)) throw Invalid("Choose the month to save from.");
            if (saveFrom < YearMonth.From(DateBounds.Min) || saveFrom > YearMonth.From(DateBounds.Max))
                throw Invalid($"The month to save from must be between {DateBounds.Min.ToString("MMMM yyyy", CultureInfo.InvariantCulture)} and {DateBounds.Max.ToString("MMMM yyyy", CultureInfo.InvariantCulture)}.");
            if (saveFrom > YearMonth.From(nextDue)) throw Invalid(ScheduledRules.SaveFromAfterDate);
            return new Wanted(kind, amount, mode, input.Priority, byDate, repeat, nextDue, IsActive: active, SaveFrom: saveFrom);
        }
        var everyMonths = byDate.EveryMonths ?? throw Invalid("Choose how many months apart it repeats.");
        if (everyMonths < 1 || everyMonths > ScheduleMapping.MaxEveryNMonths) throw Invalid("Months apart must be from 1 to 120.");
        // Left out, the day means "as stored" (the echo) or, for a rebuild, the date's own day; it is never derived here.
        var day = byDate.DayOfMonth;
        if (day is < 1 or > 31) throw Invalid("The day of the month must be from 1 to 31.");
        return new Wanted(kind, amount, mode, input.Priority, byDate, repeat, nextDue, everyMonths, day, active);
    }

    private async Task<CategoryNeedView> ViewAsync(Category category, Need? row, ScheduledItem? bill, bool unreadable) =>
        (await NeedViewAsync(category, row, bill, unreadable)) with { SaveFromDefault = YearMonth.From(clock.Today()).ToString() };

    private async Task<CategoryNeedView> NeedViewAsync(Category category, Need? row, ScheduledItem? bill, bool unreadable)
    {
        var revision = NeedStamp.Of(row, bill, category.Priority);
        var refusal = await OneNeed.WhyCannotTakeAsync(db, category);
        var mayHold = refusal is null;
        if (unreadable)
        {
            // Nothing of it can be shown: the window says so and offers every kind, and the write replaces it.
            var none = await LoanViewAsync(category, null);
            var words = refusal is null ? null : OneNeed.Refusal(refusal, category, byDate: false).Message;
            return new CategoryNeedView(NeedChoice.None, 0, NeedMode.TopUp, category.Priority, null, none, mayHold, refusal, words, revision, true);
        }
        var loan = await LoanViewAsync(category, row is null ? bill : null);
        // The words the write would refuse an unedited save with: a need by a date's when that is what is stored.
        var detail = refusal is null ? null : OneNeed.Refusal(refusal, category, byDate: row is null && bill is not null).Message;
        if (row is not null)
        {
            var kind = row.Kind switch
            {
                NeedKind.Weekly => NeedChoice.Weekly,
                NeedKind.Fortnightly => NeedChoice.Fortnightly,
                _ => NeedChoice.Monthly,
            };
            return new CategoryNeedView(kind, row.AmountCents, row.Mode, category.Priority, null, loan, mayHold, refusal, detail, revision, false);
        }
        if (bill is null) return new CategoryNeedView(NeedChoice.None, 0, NeedMode.TopUp, category.Priority, null, loan, mayHold, refusal, detail, revision, false);
        return new CategoryNeedView(NeedChoice.ByDate, bill.AmountCents, bill.Mode, category.Priority, ByDateView(bill, clock.Today()), loan, mayHold, refusal, detail,
            revision, false);
    }

    /// <summary>Whether the window can show the pattern as months and a day (it may still carry a weekend rule or an offset).</summary>
    private static bool Offered(ScheduledItem bill) =>
        bill.Pattern == SchedulePatternKind.MonthlyOnDay && bill.DayOfMonth is not null && bill.EveryN is >= 1 and <= ScheduleMapping.MaxEveryNMonths;

    /// <summary>How a need by a date repeats, in the read's terms: the same months, day, words, rule and offset its view gives.</summary>
    private static NeedPreviewRepeat RepeatOf(ScheduledItem bill)
    {
        if (bill.Pattern == SchedulePatternKind.Once) return new NeedPreviewRepeat(null, null, null, null, 0, MonthText(bill.SaveFrom));
        var offered = Offered(bill);
        return new NeedPreviewRepeat(offered ? bill.EveryN : null, offered ? bill.DayOfMonth : null, offered ? null : Words(bill),
            bill.WeekendRule == WeekendRule.None ? null : bill.WeekendRule, bill.OffsetDays);
    }

    private static NeedByDateView ByDateView(ScheduledItem bill, DateOnly today)
    {
        // Never null: an inactive need reads its next date from today too; a schedule with no date left in the bounds reads
        // its start date and says it has ended.
        var next = ReadNextDue(bill, today);
        var nextDue = next ?? bill.StartDate;
        var ended = next is null;
        var baseDue = next is { } due ? ScheduleMapping.TryToEngine(bill)?.BaseOf(due) ?? due : nextDue;
        var rule = bill.WeekendRule == WeekendRule.None ? (WeekendRule?)null : bill.WeekendRule;
        // A one-off reads its date, passed or not, and its save-from month.
        if (bill.Pattern == SchedulePatternKind.Once)
            return new NeedByDateView(bill.Id, bill.Anchor!.Value, NeedRepeat.Once, null, null, bill.IsActive, new NeedStoredRepeat(true, null, null, 0), ended, bill.Anchor.Value,
                MonthText(bill.SaveFrom));
        if (IsMonths(bill))
            return new NeedByDateView(bill.Id, nextDue, NeedRepeat.Months, bill.EveryN, bill.DayOfMonth, bill.IsActive, new NeedStoredRepeat(true, null, null, 0), ended, baseDue);
        // Monthly on a day with a rule or an offset: the window offers the pattern, and says what else is stored.
        var offered = Offered(bill);
        return new NeedByDateView(bill.Id, nextDue, NeedRepeat.Keep, offered ? bill.EveryN : null, offered ? bill.DayOfMonth : null, bill.IsActive,
            new NeedStoredRepeat(offered, offered ? null : Words(bill), rule, bill.OffsetDays), ended, baseDue);
    }

    /// <summary>A short description of a stored repeat the window no longer offers. The rule and offset are reported apart.</summary>
    internal static string Words(ScheduledItem bill)
    {
        var n = bill.EveryN ?? 1;
        string Months(string what) => n == 1 ? $"{what} of the month" : $"{what} of every {n} months";
        return bill.Pattern switch
        {
            SchedulePatternKind.EveryNWeeks => n == 1 ? "Every week" : $"Every {n} weeks",
            SchedulePatternKind.MonthlyOnDay => n == 1 ? $"Every month on the {Ordinal(bill.DayOfMonth ?? 1)}" : $"Every {n} months on the {Ordinal(bill.DayOfMonth ?? 1)}",
            SchedulePatternKind.MonthlyLastDay => Months("Last day"),
            SchedulePatternKind.MonthlyNthWeekday => Months($"{bill.Nth?.ToString() ?? "First"} {bill.Weekday?.ToString() ?? "Monday"}"),
            SchedulePatternKind.TwiceMonthly => $"The {Ordinal(bill.DayOfMonth ?? 1)} and {Ordinal(bill.SecondDayOfMonth ?? 15)} of each month",
            SchedulePatternKind.Once => "Does not repeat",
            _ => "A schedule this window does not show",
        };
    }

    /// <summary>A stored save-from month (its first day) as yyyy-MM, or null.</summary>
    private static string? MonthText(DateOnly? firstDay) => firstDay is { } day ? YearMonth.From(day).ToString() : null;

    private static string Ordinal(int day) => day.ToString(CultureInfo.InvariantCulture) + (day % 100 is 11 or 12 or 13 ? "th" : (day % 10) switch
    {
        1 => "st",
        2 => "nd",
        3 => "rd",
        _ => "th",
    });

    private async Task<NeedLoanView> LoanViewAsync(Category category, ScheduledItem? bill)
    {
        var none = new NeedLoanView(false, false, null, null, false, false);
        if (category.Kind != CategoryKind.LoanPayment) return none;
        var account = await db.Set<Account>().AsNoTracking().Where(a => a.PaymentCategoryId == category.Id).OrderBy(a => a.Id).FirstOrDefaultAsync();
        if (account is null || account.Group != AccountGroup.Loan) return none;
        // An imported loan may have no terms yet: a repayment then, with nothing to follow.
        var terms = await db.Set<LoanTerms>().AsNoTracking().FirstOrDefaultAsync(t => t.AccountId == account.Id);
        if (terms is null) return new NeedLoanView(true, false, null, null, false, false);
        var amountFollows = bill is not null && LoanRepaymentBill.AmountFollows(bill, terms.RepaymentCents);
        var scheduleFollows = bill is not null && LoanRepaymentBill.IsPlainScheduleOf(bill, terms.Frequency);
        return new NeedLoanView(true, amountFollows && scheduleFollows, terms.RepaymentCents, terms.Frequency, amountFollows, scheduleFollows);
    }

    /// <summary>
    /// Whether the need the write would store covers the loan's yearly repayments (<see cref="NeedCover"/>), on a loan's
    /// payment category whose loan has terms; null otherwise. Reads the unit of work as the write left it.
    /// </summary>
    private async Task<bool?> CoversLoanAsync(Guid id, Wanted wanted, ScheduledItem? bill)
    {
        var category = await FindAsync(id);
        if (category.Kind != CategoryKind.LoanPayment) return null;
        var account = await db.Set<Account>().AsNoTracking().Where(a => a.PaymentCategoryId == category.Id).OrderBy(a => a.Id).FirstOrDefaultAsync();
        if (account is null || account.Group != AccountGroup.Loan) return null;
        var terms = await db.Set<LoanTerms>().AsNoTracking().FirstOrDefaultAsync(t => t.AccountId == account.Id);
        if (terms is null) return null;
        return NeedCover.Covers(wanted.Kind, wanted.AmountCents, wanted.Kind == NeedChoice.ByDate ? bill : null, terms.RepaymentCents, terms.Frequency);
    }

    private async Task<Category> FindAsync(Guid id) =>
        await db.Set<Category>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no category with id {id}.");

    private const string ChooseKind = "Choose what this category needs: nothing, an amount each week, fortnight or month, or an amount by a date.";

    private const string ChooseRepeat = "Choose how often it repeats.";

    /// <summary>A body the write cannot use. The words reach a person, so they name no field of the JSON.</summary>
    private static ApiProblem Invalid(string detail) => ApiProblem.BadInput(detail, OneNeed.InvalidCode);

    private static ApiProblem Stale(string detail, string code = OneNeed.StaleCode) =>
        ApiProblem.Conflict(detail + " Read the need again before saving.", code);
}
