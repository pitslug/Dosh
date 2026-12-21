using System.Reflection;
using Budgeting.Tray.Rules;
using Velopack;
using Velopack.Sources;

namespace Budgeting.Tray;

/// <summary>
/// Velopack's three calls (docs/SPEC.md 4.35): check, download and apply, behind <see cref="IReleaseSource"/>. One check at
/// a time, the deadlines, what is ready, <c>update.json</c> and the announcement are <see cref="TrayUpdates"/>'s, in
/// Tray.Rules. Applying at start, before the tray exists, is here.
/// </summary>
internal sealed class VelopackUpdates : IReleaseSource
{
    private readonly UpdateManager manager;

    private VelopackUpdates(UpdateManager manager) => this.manager = manager;

    /// <summary>
    /// The tray's updates: none for a hand run (<c>--server</c>), a tray Velopack did not install, or an environment holding
    /// <see cref="UpdateRules.NoCheckVariable"/>; otherwise Velopack reading GitHub's releases, or the folder named by the
    /// test switch <see cref="UpdateRules.LocalSourceVariable"/>.
    /// </summary>
    public static IUpdates For(TrayArguments arguments, TrayPaths paths, TrayLog log)
    {
        if (arguments.ServerExe is not null) return new NoUpdates(paths.ConfigFolder, log);
        if (UpdateRules.SkipsCheck(Environment.GetEnvironmentVariable(UpdateRules.NoCheckVariable)))
        {
            log.Write("Update checks are switched off for this run.");
            return new NoUpdates(paths.ConfigFolder, log);
        }

        return InstalledManager(log, sayLocalSource: true) is { } manager
            ? new TrayUpdates(new VelopackUpdates(manager), paths.ConfigFolder, log, TimeProvider.System)
            : new NoUpdates(paths.ConfigFolder, log);
    }

    /// <summary>
    /// At the start of the one tray holding the single-instance lock, before its server starts (docs/SPEC.md 4.35): a
    /// downloaded update is applied, keeping this start's arguments (<c>--at-sign-in</c> included). Velopack's own apply
    /// at start is switched off, because it would also run on a second start and end the running tray and its server.
    /// Returns true when the updater has been asked to apply it and start the tray again; the caller then exits.
    /// </summary>
    public static bool ApplyPendingAtStart(TrayArguments arguments, string[] args, bool restartedByUpdater, TrayLog log)
    {
        if (arguments.ServerExe is not null) return false;
        if (InstalledManager(log, sayLocalSource: false) is not { } manager) return false;
        try
        {
            var pending = manager.UpdatePendingRestart;
            var checksOff = UpdateRules.SkipsCheck(Environment.GetEnvironmentVariable(UpdateRules.NoCheckVariable));
            if (!UpdateRules.AppliesAtStart(restartedByUpdater, pending is not null, checksOff))
            {
                if (pending is not null && restartedByUpdater)
                    log.Write("A downloaded update was not applied: the updater started this tray, so an apply may have failed.");
                return false;
            }
            log.Write("A downloaded update is applied before the server starts.");
            manager.WaitExitThenApplyUpdates(pending, silent: true, restart: true, args);
            return true;
        }
        catch (Exception e)
        {
            log.Write("The downloaded update could not be applied: " + e.GetType().Name + ".");
            return false;
        }
    }

    /// <summary>Velopack's manager for an installed tray; null for a tray Velopack did not install. Never throws.</summary>
    private static UpdateManager? InstalledManager(TrayLog log, bool sayLocalSource)
    {
        try
        {
            var informational = typeof(VelopackUpdates).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            IUpdateSource source;
            // A test switch only (UpdateRules.LocalSourceVariable): a folder of packed releases on this PC instead of GitHub,
            // so an update can be tried before anything is published. Only a test build honours it; nothing the installer
            // writes sets it.
            if (UpdateRules.LocalSource(Environment.GetEnvironmentVariable(UpdateRules.LocalSourceVariable), informational) is { } folder)
            {
                if (sayLocalSource) log.Write("Updates are read from a local folder (a test switch).");
                source = new SimpleFileSource(new DirectoryInfo(folder));
            }
            else
            {
                source = new GithubSource(UpdateRules.RepositoryUrl, null, UpdateRules.TakesPreReleases(informational));
            }

            var manager = new UpdateManager(source);
            return manager.IsInstalled ? manager : null;
        }
        catch (Exception e)
        {
            log.Write("Updates could not be set up: " + e.GetType().Name + ".");
            return null;
        }
    }

    // Velopack 1.2.161's check takes no cancellation token: its deadline is TrayUpdates' (UpdateRules.Within).
    public async Task<IFoundUpdate?> CheckForUpdatesAsync() =>
        await manager.CheckForUpdatesAsync() is { } info ? new Found(info) : null;

    // The token is the download's deadline (UpdateRules.DownloadDeadline), passed straight through.
    public Task DownloadAsync(IFoundUpdate found, CancellationToken token) =>
        manager.DownloadUpdatesAsync(((Found)found).Info, null, token);

    public IReadyUpdate? PendingRestart => manager.UpdatePendingRestart is { } asset ? new Ready(asset) : null;

    // Starts the updater, which waits for this process to end. The tray that starts again opens the browser unless the
    // arguments hold --no-browser (a Restart to update the web page asked for, docs/SPEC.md 4.35 and 4.36).
    public void Apply(IReadyUpdate ready, bool restart, IReadOnlyList<string> restartArguments) =>
        manager.WaitExitThenApplyUpdates(((Ready)ready).Asset, silent: true, restart, restartArguments.ToArray());

    private sealed class Found(UpdateInfo info) : IFoundUpdate
    {
        public UpdateInfo Info => info;

        public IReadyUpdate Target => new Ready(info.TargetFullRelease);
    }

    private sealed class Ready(VelopackAsset asset) : IReadyUpdate
    {
        public VelopackAsset Asset => asset;

        public string Version => asset.Version.ToString();
    }
}
