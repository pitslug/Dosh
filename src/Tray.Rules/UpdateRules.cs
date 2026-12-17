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
    public const string NoCheckVariable = "HOUSEHOLDBUDGET_NO_UPDATE_CHECK";

    /// <summary>
    /// A test switch: a full path to a folder of packed releases, read instead of GitHub. Only a hand test sets it (an
    /// update tried on one PC before any release exists); nothing the installer writes ever does.
    /// </summary>
    public const string LocalSourceVariable = "HOUSEHOLDBUDGET_UPDATE_SOURCE";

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

    /// <summary><see cref="LocalSourceVariable"/>'s folder, taken only as a full local path.</summary>
    public static string? LocalSource(string? value) =>
        value is { Length: > 0 } && Path.IsPathFullyQualified(value) ? value : null;

    /// <summary>Whether a ready update is one the tray has not yet announced: one notification per version.</summary>
    public static bool IsNewlyReady(string? lastAnnounced, string version) => !string.Equals(lastAnnounced, version, StringComparison.Ordinal);

    /// <summary>
    /// Set by Velopack's updater on the tray it starts after an apply (and cleared by <c>VelopackApp.Run</c>, so it is
    /// read before that).
    /// </summary>
    public const string RestartedVariable = "VELOPACK_RESTART";

    /// <summary>Whether <see cref="RestartedVariable"/>'s value marks a start the updater made: any value but blank, as Velopack reads it.</summary>
    public static bool IsRestart(string? value) => !string.IsNullOrWhiteSpace(value);

    /// <summary>
    /// Whether a downloaded update is applied at this start (docs/SPEC.md 4.35): only at an ordinary start. Never at a
    /// start the updater made, because after a failed apply it starts the old tray again, which would apply, exit and be
    /// restarted for ever; never with update checks switched off. The update stays ready for Quit, Restart to update or
    /// the next ordinary start.
    /// </summary>
    public static bool AppliesAtStart(bool restarted, bool hasPending, bool checksOff) => hasPending && !restarted && !checksOff;
}
