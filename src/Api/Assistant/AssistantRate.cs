using System.Collections.Concurrent;

namespace Budgeting.Api.Assistant;

/// <summary>
/// How many reads an assistant may make of one budget in a minute (docs/SPEC.md 4.40): each can read the whole budget, so a
/// looping assistant must not tie up a small server. Counted in a fixed window per budget, on an instance of its own that
/// shares nothing with any sign-in limit. Only a key that works reaches it, so it holds at most one entry a budget.
/// </summary>
public sealed class AssistantRate(TimeProvider clock)
{
    public const int PerMinute = 60;
    public const string Words = "That is too many reads in a minute. Wait a minute and try again.";

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<Guid, (long Start, int Count)> _windows = new();

    /// <summary>Counts one read; false, without one, once the budget's minute is used up.</summary>
    public bool TryTake(Guid budgetId)
    {
        var now = clock.GetTimestamp();
        var after = _windows.AddOrUpdate(budgetId, _ => (now, 1),
            (_, w) => clock.GetElapsedTime(w.Start, now) >= Window ? (now, 1) : (w.Start, Math.Min(w.Count + 1, PerMinute + 1)));
        return after.Count <= PerMinute;
    }
}
