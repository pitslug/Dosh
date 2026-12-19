namespace Budgeting.Tray.Rules;

/// <summary>
/// One run at a time (the tray's update check, docs/SPEC.md 4.35): a call while a run is under way gets that run's task
/// and starts nothing; a call after it ends starts a new one. Not thread-safe: the tray calls it on its own thread only.
/// A run that ends at once leaves a finished task, which is never handed out again.
/// </summary>
public sealed class OneAtATime<T>
{
    private Task<T>? current;

    /// <summary>Whether a run is under way.</summary>
    public bool IsRunning => current is { IsCompleted: false };

    /// <summary>The run under way, or a new one from <paramref name="start"/>.</summary>
    public Task<T> Run(Func<Task<T>> start)
    {
        if (current is { IsCompleted: false } running) return running;
        return current = start();
    }
}
