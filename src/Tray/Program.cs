using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Budgeting.Tray.Rules;

namespace Budgeting.Tray;

/// <summary>The tray's command line: <c>--at-sign-in</c>, and for a hand run <c>--server &lt;exe&gt; --data &lt;folder&gt;</c>.</summary>
internal sealed record Arguments(bool StartedAtSignIn, string? ServerExe, string? DataFolder)
{
    public const string AtSignIn = "--at-sign-in";
    public const string Server = "--server";
    public const string Data = "--data";

    /// <summary>
    /// Reads the arguments. <c>--server</c> needs <c>--data</c>, so a hand run never touches the real data folder.
    /// Arguments it does not know are left alone (an installer may add its own).
    /// </summary>
    public static Arguments? Parse(IReadOnlyList<string> args, out string? refusal)
    {
        var atSignIn = false;
        string? server = null, data = null;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case AtSignIn:
                    atSignIn = true;
                    break;
                case Server or Data when i + 1 >= args.Count || args[i + 1].Length == 0:
                    refusal = args[i] + " needs a path after it.";
                    return null;
                case Server:
                    server = FullPath(args[++i]);
                    break;
                case Data:
                    data = FullPath(args[++i]);
                    break;
            }
        }
        if (server is not null && data is null)
        {
            refusal = Server + " needs " + Data + " <folder> too, so a hand run never uses the real data folder.";
            return null;
        }
        refusal = null;
        return new Arguments(atSignIn, server, data);
    }

    private static string FullPath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}

/// <summary>Where everything is for this run.</summary>
internal sealed record TrayPaths(string ServerExe, string DataFolder)
{
    public string ConfigFolder => Path.Combine(DataFolder, "config");
    public string LogsFolder => Path.Combine(DataFolder, "logs");
    public string SettingsFile => Path.Combine(DataFolder, DesktopSettingsFile.FileName);
    public string DatabaseFile => Path.Combine(DataFolder, "budget.db");
    public string ServerFolder => Path.GetDirectoryName(ServerExe)!;
}

internal static class Program
{
    // The server's own default (AuthSettings.DefaultAppName), used when its publish sets no APP_NAME.
    private const string DefaultDisplayName = "Dosh";

    // The tooltip holds at most 127 characters; the longest sentence it shows adds about 40 to the name.
    private const int MaxDisplayName = 60;

    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var arguments = Arguments.Parse(args, out var refusal);
        if (arguments is null)
        {
            MessageBox.Show(refusal, DefaultDisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }

        var paths = new TrayPaths(
            arguments.ServerExe ?? Path.Combine(AppContext.BaseDirectory, "server", "Budgeting.Api.exe"),
            arguments.DataFolder ?? InstallIds.DataFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
        var displayName = DisplayName(paths.ServerFolder);

        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!;
        var sid = user.Value;

        // One tray per Windows account; the mutex grants only this account, so another cannot hold it first.
        var security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(user, MutexRights.FullControl, AccessControlType.Allow));
        Mutex mutex;
        bool owned;
        try
        {
            mutex = MutexAcl.Create(initiallyOwned: true, InstallIds.MutexName(sid), out owned, security);
        }
        catch (UnauthorizedAccessException)
        {
            return 1;
        }
        using (mutex)
        {
            if (!owned)
            {
                try { owned = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { owned = true; } // the last tray ended without releasing it
            }
            if (!owned)
            {
                // Started again while one runs: open the pages and leave the running tray alone.
                if (DesktopSettingsFile.Read(paths.SettingsFile).Port is { } port) OpenBrowser(port);
                return 0;
            }

            try
            {
                return Run(arguments, paths, displayName, sid);
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
    }

    private static int Run(Arguments arguments, TrayPaths paths, string displayName, string sid)
    {
        Directory.CreateDirectory(paths.DataFolder);
        Directory.CreateDirectory(paths.ConfigFolder);
        Directory.CreateDirectory(paths.LogsFolder);

        var log = new TrayLog(paths.LogsFolder);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            log.Write("The tray ended on an unexpected error: " + e.ExceptionObject.GetType().Name + ".");
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);

        log.Write("The tray started" + (arguments.StartedAtSignIn ? " at sign-in." : "."));
        log.Prune();

        // A crash mid-reset never leaves a password on disk past the next start.
        foreach (var leftover in Leftovers.ToDelete(paths.ConfigFolder))
        {
            try
            {
                File.Delete(leftover);
                log.Write("A password reset file left by an earlier run was deleted.");
            }
            catch (IOException e) { log.Write("A password reset file could not be deleted: " + e.GetType().Name + "."); }
            catch (UnauthorizedAccessException e) { log.Write("A password reset file could not be deleted: " + e.GetType().Name + "."); }
        }

        DesktopSettingsFile.Update(paths.SettingsFile,
            s => s.InstallId is null ? s with { InstallId = DesktopSettingsFile.NewInstallId() } : s);

        // The uninstall asks a running tray to quit through this event (docs/SPEC.md 4.35).
        using var quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, InstallIds.QuitEventName(sid));

        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        using var app = new TrayApp(arguments, paths, displayName, log, quitEvent, new NoUpdates());
        Application.Run(app);
        log.Write("The tray stopped.");
        return 0;
    }

    /// <summary>Opens the pages in the default browser.</summary>
    public static void OpenBrowser(int port)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo("http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/")
            {
                UseShellExecute = true,
            });
        }
        catch (System.ComponentModel.Win32Exception) { }
    }

    /// <summary>
    /// The display name: <c>APP_NAME</c> as the server's publish sets it (its <c>appsettings.json</c>, then
    /// <c>appsettings.Production.json</c>, as the server reads them; the tray gives the server no <c>APP_NAME</c> of its
    /// own), otherwise the server's default.
    /// </summary>
    private static string DisplayName(string serverFolder)
    {
        var name = DefaultDisplayName;
        foreach (var file in new[] { "appsettings.json", "appsettings.Production.json" })
            if (ReadAppName(Path.Combine(serverFolder, file)) is { } found) name = found;
        return name.Length > MaxDisplayName ? name[..MaxDisplayName] : name;
    }

    private static string? ReadAppName(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            // A stream, so a byte order mark an editor wrote is skipped.
            using var stream = File.OpenRead(path);
            using var doc = JsonDocument.Parse(stream,
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            string? found = null;
            // Configuration keys are matched with case ignored.
            foreach (var property in doc.RootElement.EnumerateObject())
                if (string.Equals(property.Name, "APP_NAME", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.String
                    && property.Value.GetString()?.Trim() is { Length: > 0 } value)
                    found = value;
            return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
