namespace Budgeting.Tray.Rules;

/// <summary>
/// How often the tray starts a server that exited on its own again (docs/SPEC.md 4.34): at most three times in any five
/// minutes; after that it stays stopped until the person chooses Start again. Time is measured on the monotonic
/// timestamp, so putting the wall clock back or forward neither holds restarts back nor lets more through. A restart
/// ages out once it is five minutes old or more: at exactly five minutes after the first, a fourth is allowed.
/// </summary>
public sealed class RestartLimiter(TimeProvider time)
{
    /// <summary>The most restarts in one window.</summary>
    public const int MaxRestarts = 3;

    /// <summary>The window restarts are counted in.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    private readonly Queue<long> restarts = new();

    /// <summary>Counts a restart and says yes, or says no (and counts nothing) when three fall in the last five minutes.</summary>
    public bool TryRestart()
    {
        while (restarts.Count > 0 && time.GetElapsedTime(restarts.Peek()) >= Window) restarts.Dequeue();
        if (restarts.Count >= MaxRestarts) return false;
        restarts.Enqueue(time.GetTimestamp());
        return true;
    }
}
