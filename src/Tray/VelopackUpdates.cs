using System.Reflection;
using Budgeting.Tray.Rules;
using Velopack;
using Velopack.Sources;

namespace Budgeting.Tray;

/// <summary>
/// Updates through Velopack (docs/SPEC.md 4.35): GitHub's releases checked at start and every 24 hours, a newer one
/// downloaded quietly, <c>update.json</c> written for the server, and the notification once per version. Applying is
/// only Quit's and Restart to update's work, after the server has stopped.
/// </summary>
internal sealed class VelopackUpdates : IUpdates
{
    private readonly UpdateManager manager;
    private readonly string configFolder;
    private readonly TrayLog log;
    private VelopackAsset? ready;
    private string? announced;
    private bool checking;

    private VelopackUpdates(UpdateManager manager, string configFolder, TrayLog log)
    {
        this.manager = manager;
        this.configFolder = configFolder;
        this.log = log;
    }

    public event Action? Ready;

    public bool IsReady => Volatile.Read(ref ready) is not null;

    /// <summary>
    /// The tray's updates: none for a hand run (<c>--server</c> and <c>--data</c>), a tray Velopack did not install, or an
    /// environment holding <see cref="UpdateRules.NoCheckVariable"/>; otherwise Velopack reading GitHub's releases.
    /// </summary>
    public static IUpdates For(Arguments arguments, TrayPaths paths, TrayLog log)
    {
        if (arguments.ServerExe is not null) return new NoUpdates();
        if (UpdateRules.SkipsCheck(Environment.GetEnvironmentVariable(UpdateRules.NoCheckVariable)))
        {
            log.Write("Update checks are switched off for this run.");
            return new NoUpdates();
        }

        try
        {
            var informational = typeof(VelopackUpdates).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            IUpdateSource source;
            // A test switch only (UpdateRules.LocalSourceVariable): a folder of packed releases instead of GitHub, so an
            // update can be tried on one PC before anything is published. Nothing the installer writes sets it.
            if (UpdateRules.LocalSource(Environment.GetEnvironmentVariable(UpdateRules.LocalSourceVariable)) is { } folder)
            {
                log.Write("Updates are read from a local folder (a test switch).");
                source = new SimpleFileSource(new DirectoryInfo(folder));
            }
            else
            {
                source = new GithubSource(UpdateRules.RepositoryUrl, null, UpdateRules.TakesPreReleases(informational));
            }

            var manager = new UpdateManager(source);
            if (!manager.IsInstalled) return new NoUpdates();
            return new VelopackUpdates(manager, paths.ConfigFolder, log);
        }
        catch (Exception e)
        {
            log.Write("Updates could not be set up: " + e.GetType().Name + ".");
            return new NoUpdates();
        }
    }

    public async Task CheckAsync()
    {
        if (checking) return;
        checking = true;
        try
        {
            var asset = await FindReadyAsync();
            Volatile.Write(ref ready, asset);
            if (asset is null)
            {
                Clear();
                return;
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
            if (UpdateRules.IsNewlyReady(announced, version))
            {
                announced = version;
                Ready?.Invoke();
            }
        }
        catch (Exception e)
        {
            log.Write("The update check failed: " + e.GetType().Name + ".");
        }
        finally
        {
            checking = false;
        }
    }

    /// <summary>A newer release downloaded now, or one already downloaded and waiting; null when there is none.</summary>
    private async Task<VelopackAsset?> FindReadyAsync()
    {
        var info = await manager.CheckForUpdatesAsync();
        if (info is null) return manager.UpdatePendingRestart;
        await manager.DownloadUpdatesAsync(info);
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

    public void ApplyAndExit()
    {
        if (Volatile.Read(ref ready) is not { } asset) return;
        try { manager.ApplyUpdatesAndExit(asset); }
        catch (Exception e) { log.Write("The update could not be applied: " + e.GetType().Name + "."); }
    }

    public void ApplyAndRestart()
    {
        if (Volatile.Read(ref ready) is not { } asset) return;
        // No arguments: the tray that starts again opens the browser (docs/SPEC.md 4.34).
        try { manager.ApplyUpdatesAndRestart(asset, []); }
        catch (Exception e) { log.Write("The update could not be applied: " + e.GetType().Name + "."); }
    }
}
