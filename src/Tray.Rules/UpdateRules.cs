namespace Budgeting.Tray.Rules;

/// <summary>
/// The rules the tray's updates follow (docs/SPEC.md 4.35): where it looks, which builds it takes, and the two switches
/// its own environment may hold.
/// </summary>
public static class UpdateRules
{
    /// <summary>The repository whose releases the tray reads; the same as the server's default <c>UPDATE_REPOSITORY</c>
    /// (a test reads the server's source to keep the two equal).</summary>
    public const string Repository = "pitslug/Dosh";

    /// <summary>The repository's address, as Velopack's GitHub source takes it.</summary>
    public static string RepositoryUrl => "https://github.com/" + Repository;

    /// <summary>
    /// Set to exactly <c>1</c> in the tray's own environment, the tray makes no update check at all (CI's install test, so
    /// it never asks GitHub for releases).
    /// </summary>
    public const string NoCheckVariable = "DOSH_NO_UPDATE_CHECK";

    /// <summary>
    /// A test switch: a full path to a folder of packed releases on this PC, read instead of GitHub. Only a hand test sets it
    /// (an update tried on one PC before any release exists); nothing the installer writes ever does, and only a test build
    /// honours it (<see cref="LocalSource"/>).
    /// </summary>
    public const string LocalSourceVariable = "DOSH_UPDATE_SOURCE";

    /// <summary>The running version from the assembly's informational version, without build metadata (<c>+sha</c>).</summary>
    public static string? RunningVersion(string? informational)
    {
        if (informational is null) return null;
        var plus = informational.IndexOf('+', StringComparison.Ordinal);
        var version = (plus < 0 ? informational : informational[..plus]).Trim();
        return version.Length == 0 ? null : version;
    }

    /// <summary>A test build's tray takes test builds (GitHub pre-releases) as well as releases; any other takes releases only.</summary>
    public static bool TakesPreReleases(string? informational) =>
        RunningVersion(informational) is { } version && UpdateState.IsTestBuild(version);

    /// <summary>Whether <see cref="NoCheckVariable"/>'s value switches the check off.</summary>
    public static bool SkipsCheck(string? value) => value == "1";

    /// <summary>
    /// <see cref="LocalSourceVariable"/>'s folder: honoured only by a test build (<see cref="TakesPreReleases"/>), so nothing
    /// in a person's environment can point a release's updates elsewhere, and taken only as a full path on this PC: a share
    /// (<c>\\server\share</c>, <c>//server/share</c>) or a device path (<c>\\?\</c>, <c>\\.\</c>) is refused.
    /// </summary>
    public static string? LocalSource(string? value, string? informational) =>
        TakesPreReleases(informational) && value is { Length: > 0 } && Path.IsPathFullyQualified(value)
            && !(value.Length >= 2 && value[0] is '\\' or '/' && value[1] is '\\' or '/')
            ? value
            : null;

    /// <summary>Whether a ready update is one the tray has not yet announced: one notification per version.</summary>
    public static bool IsNewlyReady(string? lastAnnounced, string version) => !string.Equals(lastAnnounced, version, StringComparison.Ordinal);

    /// <summary>
    /// Set by Velopack's updater on the tray it starts after an apply (and cleared by <c>VelopackApp.Run</c>, so it is
    /// read before that).
    /// </summary>
    public const string RestartedVariable = "VELOPACK_RESTART";

    /// <summary>
    /// The argument a Restart to update asked for by the web page gives the tray it starts again: that tray opens no
    /// browser tab, because the page that asked reloads itself (docs/SPEC.md 4.35 and 4.36).
    /// </summary>
    public const string NoBrowserArgument = "--no-browser";

    /// <summary>
    /// How old a web page's update request may be when it reaches the tray's thread (docs/SPEC.md 4.36): the server waits 2
    /// seconds for the answer, so a request older than this is ignored, never acted on after the server has said no.
    /// </summary>
    public static readonly TimeSpan RequestFreshFor = TimeSpan.FromSeconds(1.5);

    /// <summary>Whether <see cref="RestartedVariable"/>'s value marks a start the updater made: any value but blank, as Velopack reads it.</summary>
    public static bool IsRestart(string? value) => !string.IsNullOrWhiteSpace(value);

    /// <summary>
    /// Whether a downloaded update is applied at this start (docs/SPEC.md 4.35): only at an ordinary start. Never at a
    /// start the updater made, because after a failed apply it starts the old tray again, which would apply, exit and be
    /// restarted for ever; never with update checks switched off. The update stays ready for Quit, Restart to update or
    /// the next ordinary start.
    /// </summary>
    public static bool AppliesAtStart(bool restarted, bool hasPending, bool checksOff) => hasPending && !restarted && !checksOff;

    /// <summary>
    /// Whether a check's ready update is one it announces now (once per version, <see cref="IsNewlyReady"/>) or one an
    /// earlier check announced.
    /// </summary>
    public static UpdateCheckOutcome ReadyOutcome(string? lastAnnounced, string version) =>
        IsNewlyReady(lastAnnounced, version) ? UpdateCheckOutcome.NewlyReady : UpdateCheckOutcome.StillReady;

    /// <summary>
    /// How long the releases may take to answer before the check counts as failed (docs/SPEC.md 4.35), so a dead
    /// connection never holds Check for updates greyed or stops later checks.
    /// </summary>
    public static readonly TimeSpan CheckDeadline = TimeSpan.FromMinutes(2);

    /// <summary>How long a download may take before it is cancelled and the check counts as failed.</summary>
    public static readonly TimeSpan DownloadDeadline = TimeSpan.FromMinutes(30);

    /// <summary>
    /// The check's answer, or a <see cref="TimeoutException"/> once <paramref name="deadline"/> passes on
    /// <paramref name="time"/>'s clock (a failed check). The task itself is left to end: Velopack's check takes no
    /// cancellation token.
    /// </summary>
    public static Task<T> Within<T>(Task<T> task, TimeSpan deadline, TimeProvider time) => task.WaitAsync(deadline, time);

    /// <summary>What Check for updates says for a check's outcome; null when the check has said it already.</summary>
    public static string? CheckWords(UpdateCheckOutcome outcome) => outcome switch
    {
        UpdateCheckOutcome.UpToDate => TrayWords.UpToDate,
        UpdateCheckOutcome.StillReady => TrayWords.UpdateReady,
        UpdateCheckOutcome.Failed => TrayWords.CheckFailed,
        _ => null,
    };
}

/// <summary>How an update check ended (docs/SPEC.md 4.35).</summary>
public enum UpdateCheckOutcome
{
    /// <summary>Nothing newer than the running version.</summary>
    UpToDate,

    /// <summary>An update is ready that this check announced.</summary>
    NewlyReady,

    /// <summary>An update is ready that an earlier check announced.</summary>
    StillReady,

    /// <summary>The releases could not be read, or the update not downloaded.</summary>
    Failed,
}
