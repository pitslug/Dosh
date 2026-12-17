namespace Budgeting.Tray;

/// <summary>
/// The seam for updates (docs/SPEC.md 4.35), wired by package P3 with Velopack: checking GitHub's releases, the update
/// that is ready, and applying it on Quit or Restart to update. The tray asks only this; until P3 lands it is
/// <see cref="NoUpdates"/>, so Restart to update stays hidden and Quit applies nothing.
/// </summary>
internal interface IUpdates
{
    /// <summary>Raised on the tray's thread when an update has been downloaded and is ready.</summary>
    event Action? Ready;

    /// <summary>Whether an update is downloaded and ready to apply.</summary>
    bool IsReady { get; }

    /// <summary>
    /// Checks for an update and downloads it quietly (at start and every 24 hours). Never throws: a failed check or
    /// download logs the exception's type name only and is tried again at the next check.
    /// </summary>
    Task CheckAsync();

    /// <summary>After the server has stopped, on Quit: applies the ready update and exits without starting again.</summary>
    void ApplyAndExit();

    /// <summary>After the server has stopped, on Restart to update: applies the ready update and starts the tray again,
    /// opening the browser.</summary>
    void ApplyAndRestart();
}

/// <summary>No updates: the tray before P3.</summary>
internal sealed class NoUpdates : IUpdates
{
    public event Action? Ready { add { } remove { } }

    public bool IsReady => false;

    public Task CheckAsync() => Task.CompletedTask;

    public void ApplyAndExit() { }

    public void ApplyAndRestart() { }
}
