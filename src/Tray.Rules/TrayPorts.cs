namespace Budgeting.Tray.Rules;

// The ports of the tray's core (TrayCore): everything outside it, each small, so the tray's behaviour is tested on any
// system with fakes (tests/Tray.Rules.Tests) and src/Tray supplies only the Windows side.

/// <summary>One run of the server (docs/SPEC.md 4.34 "Starting and stopping").</summary>
public interface IServerRun : IDisposable
{
    /// <summary>The process id, for the log.</summary>
    int Id { get; }

    bool HasExited { get; }

    /// <summary>
    /// True once <c>/api/health</c> answers; false when the process ends first. Never gives up while the process lives.
    /// <paramref name="slow"/> is called once, on the tray's thread (the wait is started there and resumes there), after
    /// 30 seconds with no answer.
    /// </summary>
    Task<bool> WaitForHealthAsync(int port, string proof, Action slow);

    /// <summary><see cref="Stop"/> off the tray's thread.</summary>
    Task<bool> StopAsync(TimeSpan wait);

    /// <summary>
    /// Closes the server's input, waits up to <paramref name="wait"/> for it to finish, then ends it. Blocks. True when it
    /// finished by itself.
    /// </summary>
    bool Stop(TimeSpan wait);
}

/// <summary>Starts the server's runs.</summary>
public interface IServerLauncher
{
    /// <summary>
    /// Starts a run with exactly <paramref name="environment"/>. <paramref name="exitedOnItsOwn"/> is called, on any
    /// thread, with the exit code when the run ends with no stop asked. Throws when the server cannot be started.
    /// </summary>
    IServerRun Start(IReadOnlyDictionary<string, string> environment, Action<IServerRun, int> exitedOnItsOwn);
}

/// <summary>Takes one copy of the budget into a folder (docs/SPEC.md 4.34 "Backups"), off the tray's thread.</summary>
public interface IBackupCopier
{
    /// <summary>True when the copy was saved. Never throws for a copy that could not be made.</summary>
    Task<bool> CopyAsync(string folder, string installId);
}

/// <summary>What the person chose when the port was taken.</summary>
public enum PortChoice { Closed, Retry, UseAnotherPort }

/// <summary>
/// The tray's own questions. Each is modal: the call returns when the question closes, and the tray's menu stays live
/// meanwhile (the core counts each as busy).
/// </summary>
public interface ITrayDialogs
{
    /// <summary>"Another program is using port &lt;n&gt;." with Retry, Use another port and Open logs folder.</summary>
    PortChoice AskPort(int port);

    /// <summary>A sentence and a row of buttons; the index of the button pressed, or -1 when the window was closed.</summary>
    int Ask(string text, IReadOnlyList<string> buttons);

    /// <summary>The folder picker, opened at <paramref name="startAt"/> when given; the folder chosen, or null.</summary>
    string? ChooseFolder(string? startAt);

    /// <summary>The reset dialog; <paramref name="refuseNow"/> is asked on OK for busy words. The request, or null.</summary>
    ResetRequest? AskReset(Func<string?> refuseNow);

    /// <summary>A sentence with OK.</summary>
    void Tell(string text);

    /// <summary>Closes every open question; each answers as closed.</summary>
    void CloseAll();
}

/// <summary>The icon's three looks.</summary>
public enum TrayLook { Running, Upgrading, Stopped }

/// <summary>What each menu entry shows that can change (docs/SPEC.md 4.34 "Menu"); Open, More, Quit and Open logs folder never do.</summary>
public sealed record MenuState(
    bool StartAgainVisible,
    bool StartAgainEnabled,
    bool RestartToUpdateVisible,
    bool RestartToUpdateEnabled,
    bool LastBackupFailedVisible,
    bool CheckForUpdatesVisible,
    bool CheckForUpdatesEnabled,
    bool ResetPasswordEnabled,
    bool BackupFolderEnabled,
    string BackupFolderText,
    string? BackupFolderToolTip);

/// <summary>The tray's place on the desktop: its icon and menu, notifications, the browser, and what it asks of Windows.</summary>
public interface ITrayDesktop
{
    void ShowIcon(TrayLook look, string text);

    void Draw(MenuState menu);

    /// <summary>A notification; called only while the tray is open.</summary>
    void Notify(string text);

    /// <summary>Opens an address <see cref="PageAddress.New"/> made in the default browser.</summary>
    void OpenBrowser(string address);

    /// <summary>
    /// The tray has written its answer to the web page's update request: sets the update-answered event the server waits on
    /// (<see cref="InstallIds.UpdateAnsweredEventName"/>, docs/SPEC.md 4.36). Not called for a request given no answer.
    /// </summary>
    void UpdateRequestAnswered();

    /// <summary>The Documents folder Windows reports, or null.</summary>
    string? DocumentsFolder { get; }

    bool PortIsFree(int port);

    /// <summary>
    /// Whether a program other than the server (its process id) still holds a connection at the port
    /// (<see cref="PortConnections.HeldElsewhere"/>). Throws <see cref="System.ComponentModel.Win32Exception"/> when Windows
    /// does not say.
    /// </summary>
    bool PortHeldElsewhere(int port, int serverProcess);

    /// <summary>
    /// Whether a second start may ask this tray for the pages (the open event, docs/SPEC.md 4.34): false from the moment the
    /// tray starts to leave, so a second start finds no event and waits for the lock instead; true again when a failed
    /// Restart to update keeps the tray.
    /// </summary>
    void TakeOpenRequests(bool take);

    /// <summary>The tray closes: its icon goes, its message loop ends.</summary>
    void Close();
}

/// <summary>The settings file (<see cref="DesktopSettingsFile"/>); both calls may throw <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>.</summary>
public interface ISettingsFile
{
    DesktopSettings Read();

    DesktopSettings Update(Func<DesktopSettings, DesktopSettings> change);
}

/// <summary><see cref="ISettingsFile"/> over <c>desktop.json</c>.</summary>
public sealed class DesktopSettingsStore(string path) : ISettingsFile
{
    public DesktopSettings Read() => DesktopSettingsFile.Read(path);

    public DesktopSettings Update(Func<DesktopSettings, DesktopSettings> change) => DesktopSettingsFile.Update(path, change);
}

/// <summary>The tray's log: fixed words, ids, counts and type names only (docs/SPEC.md 4.34).</summary>
public interface ITrayLog
{
    void Write(string line);

    /// <summary>Deletes the logs older than 14 days.</summary>
    void Prune();
}

/// <summary>The tray's one thread.</summary>
public interface ITrayThread
{
    /// <summary>Runs <paramref name="action"/> later on the tray's thread; throws <see cref="InvalidOperationException"/> once it has gone.</summary>
    void Post(Action action);
}

/// <summary>How the tray is started.</summary>
public sealed record TrayOptions(string DisplayName, string DataFolder, bool StartedAtSignIn)
{
    /// <summary>Started with <see cref="TrayArguments.WithoutBrowser"/>: no browser tab.</summary>
    public bool NoBrowser { get; init; }

    /// <summary>The update event's name (<see cref="InstallIds.UpdateEventName"/>), given to the server; null for none.</summary>
    public string? UpdateEventName { get; init; }

    /// <summary>
    /// The update check event's name (<see cref="InstallIds.UpdateCheckEventName"/>), given to the server only while the tray
    /// checks for updates; null for none.
    /// </summary>
    public string? UpdateCheckEventName { get; init; }
}

/// <summary>Every port the core is given.</summary>
public sealed record TrayPorts(
    IServerLauncher Server,
    IUpdates Updates,
    IBackupCopier Backups,
    ITrayDialogs Dialogs,
    ITrayDesktop Desktop,
    ISettingsFile Settings,
    ITrayLog Log,
    ITrayThread Thread,
    TimeProvider Time,
    Func<string, string?> EnvironmentVariable);
