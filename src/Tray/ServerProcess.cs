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
internal sealed class ServerProcess : IDisposable
{
    /// <summary>How long a stop waits for the server to finish after its input is closed, before it is ended.</summary>
    public static readonly TimeSpan StopWait = TimeSpan.FromSeconds(15);

    /// <summary>How long the server may take to answer before the tray says it is upgrading.</summary>
    public static readonly TimeSpan SlowStart = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan HealthPoll = TimeSpan.FromMilliseconds(500);

    private readonly Process process;
    private readonly string logsFolder;
    private readonly object logGate = new();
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
        Action<ServerProcess, int> exitedOnItsOwn)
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
        lock (logGate)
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
    /// Waits until <c>/api/health</c> answers (true) or the process ends (false). It never gives up while the process is
    /// alive: the server migrates before it listens, and a server that is still starting is never ended.
    /// <paramref name="slow"/> is called once, after 30 seconds without an answer.
    /// </summary>
    public async Task<bool> WaitForHealthAsync(int port, Action slow)
    {
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
        var url = new Uri("http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/api/health");
        var started = Stopwatch.StartNew();
        var saidSlow = false;
        while (!HasExited)
        {
            try
            {
                using var answer = await client.GetAsync(url);
                if (answer.IsSuccessStatusCode) return !HasExited;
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

    /// <summary>
    /// Stops the server: closes its input, waits up to 15 seconds for it to finish, then ends it. Blocks; safe to call more
    /// than once and from any thread. Returns true when it finished by itself.
    /// </summary>
    public bool Stop()
    {
        lock (stopGate)
        {
            stopAsked = true;
            if (HasExited) return true;
            try { process.StandardInput.Close(); }
            catch (IOException) { }
            catch (InvalidOperationException) { }

            if (process.WaitForExit(StopWait)) return true;
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            process.WaitForExit(TimeSpan.FromSeconds(5));
            return false;
        }
    }

    public void Dispose() => process.Dispose();
}
