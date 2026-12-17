namespace Budgeting.Api.About;

/// <summary>
/// The newest release the check found on a server (docs/SPEC.md 4.36), held in memory only. A singleton; set only by
/// <see cref="UpdateCheck"/>, and kept when a check fails.
/// </summary>
public sealed class LatestRelease
{
    private volatile Held? _held;

    /// <summary>The release's version (<c>X.Y.Z</c>) and its GitHub page, or null before any check has kept one.</summary>
    public (string Version, string Url)? Current => _held is { } h ? (h.Version, h.Url) : null;

    internal void Set(string version, string url) => _held = new Held(version, url);

    private sealed record Held(string Version, string Url);
}

/// <summary>
/// The version this app runs as, for the version read (docs/SPEC.md 4.36). A singleton answering <see cref="AppVersion.Current"/>;
/// a test host replaces it to run as a release (every local and test build is <c>0.0.0-dev</c>, below every release).
/// </summary>
public class RunningVersion
{
    public virtual string Value => AppVersion.Current;
}
