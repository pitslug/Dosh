using Budgeting.Tray.Rules;

namespace Budgeting.Tray;

/// <summary>
/// The seam for updates (docs/SPEC.md 4.35): checking GitHub's releases, the update that is ready, and applying it on
/// Quit or Restart to update. The tray asks only this: <see cref="VelopackUpdates"/> for an installed tray,
/// <see cref="NoUpdates"/> otherwise, so Restart to update stays hidden and Quit applies nothing.
/// </summary>
internal interface IUpdates
{
    /// <summary>Raised on the tray's thread when an update has been downloaded and is ready.</summary>
    event Action? Ready;

    /// <summary>Whether an update is downloaded and ready to apply.</summary>
    bool IsReady { get; }

    /// <summary>Whether this tray checks for updates at all; Check for updates is shown only while it does.</summary>
    bool Checks { get; }

    /// <summary>
    /// Whether a check (and its download) is under way. Restart to update waits for it, so it never applies an older
    /// ready update while a newer one is being fetched.
    /// </summary>
    bool IsChecking { get; }

    /// <summary>
    /// Checks for an update and downloads it quietly (at start, every 24 hours and on Check for updates). A call while a
    /// check is under way answers that check's outcome rather than starting another. Never throws: a failed check or
    /// download logs the exception's type name only, answers <see cref="UpdateCheckOutcome.Failed"/> and is tried again
    /// at the next check.
    /// </summary>
    Task<UpdateCheckOutcome> CheckAsync();

    /// <summary>After the server has stopped, on Quit: starts applying the ready update once the tray has exited, without
    /// starting again. False when the updater could not be started (logged).</summary>
    bool ApplyAndExit();

    /// <summary>After the server has stopped, on Restart to update: starts applying the ready update once the tray has
    /// exited, then starts the tray again, opening the browser. False when the updater could not be started (logged).</summary>
    bool ApplyAndRestart();
}

/// <summary>No updates: a hand run, a tray Velopack did not install, or update checks switched off.</summary>
internal sealed class NoUpdates : IUpdates
{
    public event Action? Ready { add { } remove { } }

    public bool IsReady => false;

    public bool Checks => false;

    public bool IsChecking => false;

    public Task<UpdateCheckOutcome> CheckAsync() => Task.FromResult(UpdateCheckOutcome.UpToDate);

    public bool ApplyAndExit() => false;

    public bool ApplyAndRestart() => false;
}
