using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Budgeting.Tray.Rules;

namespace Budgeting.Tray;

/// <summary>
/// One run of the server (docs/SPEC.md 4.34 "Starting and stopping"): started only through <see cref="ServerLaunch"/>, its
/// standard input held open (closing it asks the server to stop), its output appended to <c>logs\server-&lt;day&gt;.log</c>.
/// A run that exits without <see cref="Stop"/> having been asked reports it through the callback given at the start.
/// </summary>
internal sealed class ServerProcess : IServerRun
{
    /// <summary>How long the server may take to answer before the tray says it is upgrading.</summary>
    public static readonly TimeSpan SlowStart = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan HealthPoll = TimeSpan.FromMilliseconds(500);

    private readonly Process process;
    private readonly string logsFolder;
    // One gate for every run, so two runs' lines (a stop overlapping the next start) never interleave in one file.
    private static readonly object LogGate = new();
    private readonly object stopGate = new();
    private volatile bool stopAsked;

    private ServerProcess(Process process, string logsFolder)
    {
        this.process = process;
        this.logsFolder = logsFolder;
    }

    public int Id { get; private set; }

    public bool HasExited
    {
        get
        {
            try { return process.HasExited; }
            catch (InvalidOperationException) { return true; }
        }
    }

    /// <summary>
    /// Starts the server. <paramref name="exitedOnItsOwn"/> is called (on a pool thread) with the exit code when the
    /// process ends without a stop having been asked. Throws <see cref="Win32Exception"/> when the executable cannot be
    /// started.
    /// </summary>
    public static ServerProcess Start(string serverExe, IReadOnlyDictionary<string, string> environment, string logsFolder,
        Action<IServerRun, int> exitedOnItsOwn)
    {
        var process = new Process { StartInfo = ServerLaunch.StartInfo(serverExe, environment), EnableRaisingEvents = true };
        var run = new ServerProcess(process, logsFolder);
        process.OutputDataReceived += (_, e) => run.Append(e.Data);
        process.ErrorDataReceived += (_, e) => run.Append(e.Data);
        process.Exited += (_, _) =>
        {
            int code;
            try { code = process.ExitCode; }
            catch (InvalidOperationException) { code = -1; }
            if (!run.stopAsked) exitedOnItsOwn(run, code);
        };
        try
        {
            process.Start();
        }
        catch
        {
            process.Dispose();
            throw;
        }
        run.Id = process.Id;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return run;
    }

    private void Append(string? line)
    {
        if (line is null) return;
        // The account's folders by their names, so a pasted log never carries the account's name (an exception's text on
        // standard error included).
        line = LogFiles.ForLog(line, Environment.GetEnvironmentVariable);
        lock (LogGate)
        {
            try
            {
                File.AppendAllText(Path.Combine(logsFolder, LogFiles.ServerLog(DateTime.Now)), line + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Waits until <c>/api/health</c> answers with this start's <paramref name="proof"/> (true) or the process ends (false).
    /// An answer without it is another program holding the port while the server migrates, and is no answer
    /// (<see cref="ServerHealth"/>). It never gives up while the process is alive: the server migrates before it listens,
    /// and a server that is still starting is never ended. <paramref name="slow"/> is called once, after 30 seconds without
    /// an answer.
    /// </summary>
    public async Task<bool> WaitForHealthAsync(int port, string proof, Action slow)
    {
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(2),
        };
        var url = new Uri("http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/api/health");
        var started = Stopwatch.StartNew();
        var saidSlow = false;
        while (!HasExited)
        {
            try
            {
                using var answer = await client.GetAsync(url);
                var carried = answer.Headers.TryGetValues(ServerHealth.ProofHeader, out var values) ? values : null;
                if (ServerHealth.IsOurs((int)answer.StatusCode, carried, proof)) return !HasExited;
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }

            if (!saidSlow && started.Elapsed >= SlowStart)
            {
                saidSlow = true;
                slow();
            }
            await Task.Delay(HealthPoll);
        }
        return false;
    }

    /// <summary><see cref="Stop"/> on a pool thread, so the tray's thread is never held for the wait.</summary>
    public Task<bool> StopAsync(TimeSpan wait) => Task.Run(() => Stop(wait));

    /// <summary>
    /// Stops the server: closes its input, waits up to <paramref name="wait"/> for it to finish, then ends it. Blocks; safe
    /// to call more than once and from any thread. Returns true when it finished by itself.
    /// </summary>
    public bool Stop(TimeSpan wait)
    {
        lock (stopGate)
        {
            stopAsked = true;
            if (HasExited) return true;
            try { process.StandardInput.Close(); }
            catch (IOException) { }
            catch (InvalidOperationException) { }

            if (process.WaitForExit(wait)) return true;
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            process.WaitForExit(TimeSpan.FromSeconds(1));
            return false;
        }
    }

    public void Dispose() => process.Dispose();
}

/// <summary>Starts the server's runs from the install's executable, its output to the logs folder.</summary>
internal sealed class ServerLauncher(TrayPaths paths) : IServerLauncher
{
    public IServerRun Start(IReadOnlyDictionary<string, string> environment, Action<IServerRun, int> exitedOnItsOwn) =>
        ServerProcess.Start(paths.ServerExe, environment, paths.LogsFolder, exitedOnItsOwn);
}
