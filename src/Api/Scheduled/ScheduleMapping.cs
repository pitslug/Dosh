using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;
using Budgeting.Engine;
using Budgeting.Engine.Scheduling;

namespace Budgeting.Api.Scheduled;

/// <summary>The <c>schedule</c> object of the API (SPEC 4.3). Fields the pattern does not use are null.</summary>
public sealed record ScheduleDto(
    SchedulePatternKind? Pattern,
    DateOnly? Anchor,
    int? EveryN,
    int? DayOfMonth,
    int? SecondDayOfMonth,
    WeekOfMonth? Nth,
    DayOfWeek? Weekday,
    int? OffsetDays,
    WeekendRule? WeekendRule);

/// <summary>
/// Turns stored schedule fields into the engine's <see cref="Schedule"/>. The engine is the only judge of what
/// a valid schedule is: whatever it refuses is refused here as a 400 carrying its reason.
/// </summary>
public static class ScheduleMapping
{
    /// <summary>The largest <c>everyN</c> an edit may send for every n weeks (two years).</summary>
    public const int MaxEveryNWeeks = 104;

    /// <summary>The largest <c>everyN</c> an edit may send for the monthly patterns (ten years).</summary>
    public const int MaxEveryNMonths = 120;

    /// <summary>
    /// The engine schedule for an item, or null when it holds a word the app does not know (<see cref="StoredShapes"/>): a row
    /// stored before choices had to be words, or written by a later version. It is the only way code outside this class
    /// builds a schedule from an item (<c>ScheduleMappingSourceTests</c> checks that nothing calls a raw conversion), so an
    /// unreadable row is skipped and never throws. A readable item was checked when it was saved, so this does not throw.
    /// </summary>
    public static Schedule? TryToEngine(ScheduledItem item) => StoredShapes.IsReadable(item) ? Build(item) : null;

    /// <summary>
    /// Copies the request's schedule onto the item, keeping only the fields its pattern uses, then builds the
    /// engine schedule to check it. A one-off (<see cref="SchedulePatternKind.Once"/>) keeps its date exactly as sent; any
    /// other pattern clears the item's save-from month, which only a one-off holds. The caller sets a one-off's save-from
    /// month and start date, and <c>ScheduledRules.OneOffRefusalAsync</c> judges its shape.
    /// </summary>
    public static void Apply(ScheduledItem item, ScheduleDto? dto)
    {
        if (dto is null) throw ApiProblem.BadInput("schedule is required.");
        var pattern = dto.Pattern ?? throw ApiProblem.BadInput(
            "schedule.pattern is required: everyNWeeks, monthlyOnDay, monthlyLastDay, monthlyNthWeekday, twiceMonthly or once.");

        if (dto.Anchor is { } anchor) DateBounds.Check(anchor, "schedule.anchor");
        var usesAnchor = pattern != SchedulePatternKind.TwiceMonthly;
        var usesEveryN = pattern is not (SchedulePatternKind.TwiceMonthly or SchedulePatternKind.Once);
        // Bounded for every edit that sends a schedule (SPEC 4.9). A stored value above it is still read as stored.
        if (usesEveryN && dto.EveryN is { } everyN && (everyN < 1 || everyN > (pattern == SchedulePatternKind.EveryNWeeks ? MaxEveryNWeeks : MaxEveryNMonths)))
            throw ApiProblem.BadInput("The schedule is not valid: everyN must be from 1 to 104 weeks or 1 to 120 months.");
        item.Pattern = pattern;
        // For the monthly patterns only the anchor's month counts, so it is stored as that month's first day. Every n weeks
        // and a one-off keep the date as sent.
        item.Anchor = !usesAnchor ? null
            : pattern is SchedulePatternKind.EveryNWeeks or SchedulePatternKind.Once || dto.Anchor is null ? dto.Anchor
            : YearMonth.From(dto.Anchor.Value).First;
        if (pattern != SchedulePatternKind.Once) item.SaveFrom = null;
        item.EveryN = usesEveryN ? dto.EveryN ?? 1 : null;
        item.DayOfMonth = pattern is SchedulePatternKind.MonthlyOnDay or SchedulePatternKind.TwiceMonthly ? dto.DayOfMonth : null;
        item.SecondDayOfMonth = pattern == SchedulePatternKind.TwiceMonthly ? dto.SecondDayOfMonth : null;
        item.Nth = pattern == SchedulePatternKind.MonthlyNthWeekday ? dto.Nth : null;
        item.Weekday = pattern == SchedulePatternKind.MonthlyNthWeekday ? dto.Weekday : null;
        item.OffsetDays = dto.OffsetDays ?? 0;
        item.WeekendRule = dto.WeekendRule ?? WeekendRule.None;

        try
        {
            Build(item);
        }
        catch (ArgumentException e)
        {
            throw ApiProblem.BadInput($"The schedule is not valid: {Reason(e)}");
        }
    }

    public static ScheduleDto ToDto(ScheduledItem item) => new(
        item.Pattern, item.Anchor, item.EveryN, item.DayOfMonth, item.SecondDayOfMonth, item.Nth, item.Weekday, item.OffsetDays, item.WeekendRule);

    private static Schedule Build(ScheduledItem item)
    {
        SchedulePattern pattern = item.Pattern switch
        {
            SchedulePatternKind.EveryNWeeks => new EveryNWeeks(
                item.Anchor ?? throw new ArgumentException("Every n weeks needs an anchor date it falls on."), item.EveryN ?? 1),
            SchedulePatternKind.MonthlyOnDay => new MonthlyOnDay(
                item.DayOfMonth ?? throw new ArgumentException("Monthly on a day needs dayOfMonth."), item.EveryN ?? 1, AnchorMonth(item)),
            SchedulePatternKind.MonthlyLastDay => new MonthlyLastDay(item.EveryN ?? 1, AnchorMonth(item)),
            SchedulePatternKind.MonthlyNthWeekday => new MonthlyNthWeekday(
                item.Nth ?? throw new ArgumentException("Monthly on a weekday needs nth: first, second, third, fourth or last."),
                item.Weekday ?? throw new ArgumentException("Monthly on a weekday needs weekday."),
                item.EveryN ?? 1,
                AnchorMonth(item)),
            SchedulePatternKind.TwiceMonthly => new TwiceMonthly(
                item.DayOfMonth ?? throw new ArgumentException("Twice monthly needs dayOfMonth."),
                item.SecondDayOfMonth ?? throw new ArgumentException("Twice monthly needs secondDayOfMonth.")),
            SchedulePatternKind.Once => new Once(item.Anchor ?? throw new ArgumentException("A need that does not repeat needs its date.")),
            _ => throw new ArgumentException("Unknown schedule pattern."),
        };
        return new Schedule(pattern, item.OffsetDays, item.WeekendRule);
    }

    private static YearMonth? AnchorMonth(ScheduledItem item) => item.Anchor is { } anchor ? YearMonth.From(anchor) : null;

    /// <summary>The engine's message without the parameter name and value it appends.</summary>
    private static string Reason(ArgumentException e)
    {
        var text = e.Message.Split('\n')[0].TrimEnd('\r');
        var cut = text.IndexOf(" (Parameter", StringComparison.Ordinal);
        return cut >= 0 ? text[..cut] : text;
    }
}
