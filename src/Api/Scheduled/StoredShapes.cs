using System.Collections.Concurrent;
using Budgeting.Api.Categories;
using Budgeting.Api.Logging;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;

namespace Budgeting.Api.Scheduled;

/// <summary>
/// Whether a stored need or scheduled item holds only words the app knows (docs/SPEC.md 4.9). A row stored before enums had
/// to be words can hold a number outside its enum (a <c>Needs</c> row of kind 7), and a word from a later version can be
/// unknown here; such a row is left out of every budget read and of the scheduled items' list, with an Error event naming
/// its type and id only (once per row in a process), so one bad row never breaks the budget. The need read says it could not
/// be read, and setting the need again replaces it. Unknown text reaches here as an out-of-range value through
/// <see cref="Data.StoredWordConverter{TEnum}"/>; every reader that builds a schedule or an engine need from a stored row
/// checks <see cref="IsReadable(ScheduledItem)"/> first.
/// </summary>
public static class StoredShapes
{
    /// <summary>A <c>Needs</c> row is weekly, fortnightly or monthly, top up or set aside.</summary>
    public static bool IsReadable(Categories.Need row) =>
        row.Kind is NeedKind.Weekly or NeedKind.Fortnightly or NeedKind.Monthly && KnownMode(row.Mode);

    /// <summary>
    /// A scheduled item's kind, mode, pattern, weekend rule and, when set, nth week and weekday are words the app knows; and it
    /// holds a save-from month exactly when it is a one-off, which has the whole one-off shape: its date, a start date equal to
    /// it, no offset and no weekend rule (<see cref="ScheduledRules.OneOffRefusalAsync"/>). So stored data can never make the
    /// engine throw (<c>BillNeed</c> refuses a save-from month without a one-off, and a one-off without one), and the read and the
    /// echo agree on its date.
    /// </summary>
    public static bool IsReadable(ScheduledItem item) =>
        item.Kind is ScheduledKind.Bill or ScheduledKind.Pay && KnownMode(item.Mode) && Enum.IsDefined(item.Pattern) && Enum.IsDefined(item.WeekendRule)
        && (item.Nth is not { } nth || Enum.IsDefined(nth)) && (item.Weekday is not { } day || Enum.IsDefined(day))
        && (item.Pattern == SchedulePatternKind.Once) == (item.SaveFrom is not null)
        && (item.Pattern != SchedulePatternKind.Once
            || item.Anchor is { } date && item.StartDate == date && item.OffsetDays == 0 && item.WeekendRule == WeekendRule.None);

    private static bool KnownMode(NeedMode mode) => mode is NeedMode.TopUp or NeedMode.SetAside;

    /// <summary>The readable rows, in their order; each one left out is logged by type and id.</summary>
    public static List<Categories.Need> Readable(IEnumerable<Categories.Need> rows, ILogger logger) => Keep(rows, IsReadable, r => r.Id, "Need", logger);

    /// <summary>The readable items, in their order; each one left out is logged by type and id.</summary>
    public static List<ScheduledItem> Readable(IEnumerable<ScheduledItem> items, ILogger logger) => Keep(items, IsReadable, i => i.Id, "ScheduledItem", logger);

    /// <summary>The rows already logged in this process: each is logged once, not on every read.</summary>
    private static readonly ConcurrentDictionary<Guid, byte> Logged = new();

    private static List<T> Keep<T>(IEnumerable<T> rows, Func<T, bool> readable, Func<T, Guid> id, string type, ILogger logger)
    {
        var kept = new List<T>();
        foreach (var row in rows)
        {
            if (readable(row)) kept.Add(row);
            else if (Logged.TryAdd(id(row), 0)) AppEvents.UnreadableStoredRow(logger, type, id(row));
        }
        return kept;
    }
}
