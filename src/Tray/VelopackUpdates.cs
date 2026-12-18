using System.Reflection;
using Budgeting.Tray.Rules;
using Velopack;
using Velopack.Sources;

namespace Budgeting.Tray;

/// <summary>
/// Updates through Velopack (docs/SPEC.md 4.35): GitHub's releases checked at start, every 24 hours and on Check for
/// updates, one check at a time and each within its deadlines, a newer one downloaded quietly, <c>update.json</c>
/// written for the server, and the notification once per version. Applying is only Quit's and Restart to update's work,
/// after the server has stopped.
/// </summary>
internal sealed class VelopackUpdates : IUpdates
{
    private readonly UpdateManager manager;
    private readonly string configFolder;
    private readonly TrayLog log;
    private VelopackAsset? ready;
    private string? announced;
    private readonly OneAtATime<UpdateCheckOutcome> checks = new();

    private VelopackUpdates(UpdateManager manager, string configFolder, TrayLog log)
    {
        this.manager = manager;
        this.configFolder = configFolder;
        this.log = log;
    }

    public event Action? Ready;

    public bool IsReady => Volatile.Read(ref ready) is not null;

    public bool Checks => true;

    public bool IsChecking => checks.IsRunning;

    /// <summary>
    /// The tray's updates: none for a hand run (<c>--server</c>), a tray Velopack did not install, or an environment holding
    /// <see cref="UpdateRules.NoCheckVariable"/>; otherwise Velopack reading GitHub's releases, or the folder named by the
    /// test switch <see cref="UpdateRules.LocalSourceVariable"/>.
    /// </summary>
    public static IUpdates For(Arguments arguments, TrayPaths paths, TrayLog log)
    {
        if (arguments.ServerExe is not null) return new NoUpdates();
        if (UpdateRules.SkipsCheck(Environment.GetEnvironmentVariable(UpdateRules.NoCheckVariable)))
        {
            log.Write("Update checks are switched off for this run.");
            return new NoUpdates();
        }

        return InstalledManager(log, sayLocalSource: true) is { } manager
            ? new VelopackUpdates(manager, paths.ConfigFolder, log)
            : new NoUpdates();
    }

    /// <summary>
    /// At the start of the one tray holding the single-instance name, before its server starts (docs/SPEC.md 4.35): a
    /// downloaded update is applied, keeping this start's arguments (<c>--at-sign-in</c> included). Velopack's own apply
    /// at start is switched off, because it would also run on a second start and end the running tray and its server.
    /// Returns true when the updater has been asked to apply it and start the tray again; the caller then exits.
    /// </summary>
    public static bool ApplyPendingAtStart(Arguments arguments, string[] args, bool restartedByUpdater, TrayLog log)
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
            // A test switch only (UpdateRules.LocalSourceVariable): a folder of packed releases instead of GitHub, so an
            // update can be tried on one PC before anything is published. Nothing the installer writes sets it.
            if (UpdateRules.LocalSource(Environment.GetEnvironmentVariable(UpdateRules.LocalSourceVariable)) is { } folder)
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

    /// <summary>Called on the tray's thread only: a check still under way is answered, not started again.</summary>
    public Task<UpdateCheckOutcome> CheckAsync() => checks.Run(RunCheckAsync);

    private async Task<UpdateCheckOutcome> RunCheckAsync()
    {
        try
        {
            var asset = await FindReadyAsync();
            Volatile.Write(ref ready, asset);
            if (asset is null)
            {
                Clear();
                return UpdateCheckOutcome.UpToDate;
            }

            var version = asset.Version.ToString();
            try
            {
                UpdateState.WriteReady(configFolder, version);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Written again at the next check; the update is still ready for Quit and Restart to update.
                log.Write("The ready update could not be written for the server: " + e.GetType().Name + ".");
            }
            var outcome = UpdateRules.ReadyOutcome(announced, version);
            if (outcome == UpdateCheckOutcome.NewlyReady)
            {
                announced = version;
                Ready?.Invoke();
            }
            return outcome;
        }
        catch (Exception e)
        {
            log.Write("The update check failed: " + e.GetType().Name + ".");
            return UpdateCheckOutcome.Failed;
        }
    }

    /// <summary>A newer release downloaded now, or one already downloaded and waiting; null when there is none.</summary>
    private async Task<VelopackAsset?> FindReadyAsync()
    {
        // A check past its deadline throws TimeoutException (a failed check); Velopack's own request is left to end.
        var info = await UpdateRules.Within(manager.CheckForUpdatesAsync(), UpdateRules.CheckDeadline);
        if (info is null) return manager.UpdatePendingRestart;
        using var deadline = new CancellationTokenSource(UpdateRules.DownloadDeadline);
        await manager.DownloadUpdatesAsync(info, null, deadline.Token);
        return info.TargetFullRelease;
    }

    private void Clear()
    {
        try { UpdateState.Clear(configFolder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Write("The ready update's file could not be removed: " + e.GetType().Name + ".");
        }
    }

    public bool ApplyAndExit() => Apply(restart: false);

    public bool ApplyAndRestart() => Apply(restart: true);

    // Starts the updater, which waits for this process to end (60 seconds at most): the tray then closes as it always
    // does, so Application.Run returns, the last log line is written and the single-instance name is let go first.
    private bool Apply(bool restart)
    {
        if (Volatile.Read(ref ready) is not { } asset) return false;
        // No arguments on a restart: the tray that starts again opens the browser (docs/SPEC.md 4.34).
        try
        {
            manager.WaitExitThenApplyUpdates(asset, silent: true, restart, []);
            return true;
        }
        catch (Exception e)
        {
            log.Write("The update could not be applied: " + e.GetType().Name + ".");
            return false;
        }
    }
}
