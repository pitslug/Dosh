using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Budgeting.Tray.Rules;

namespace Budgeting.Tray.Smoke;

/// <summary>A step that failed, with the fixed words the smoke test prints for it.</summary>
internal sealed class SmokeFailure(string message) : Exception(message);

/// <summary>
/// The smoke test of the published server (docs/SPEC.md 4.35 "CI"; docs/PLAN-next.md Part P2). Usage:
/// <c>Budgeting.Tray.Smoke &lt;server publish folder&gt;</c>. It starts the server exactly as the tray does (4.34's
/// environment through <see cref="ServerEnvironment"/>, the start through <see cref="ServerLaunch"/>) on a fresh sqlite
/// file, creates the first user through the set-up screen's endpoint, signs in, reads the budget, stops the server by
/// closing its input, checks the write-ahead log is empty, then starts it again on the same file and reads again. Any
/// failure exits 1 with a fixed message and the last 50 lines of the server's output.
/// </summary>
internal static class Program
{
    /// <summary>The port the server is given: the first of the tray's range.</summary>
    private const int ServerPort = Ports.First;

    /// <summary>Planted in this process's own environment; the server must never answer on it (its environment is cleared).</summary>
    private const int PlantedPort = 47999;

    private static readonly TimeSpan HealthCap = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan StopCap = TimeSpan.FromSeconds(15);

    // Synthetic credentials for a throwaway database that is deleted when the test ends.
    private const string Username = "smoke";
    private const string DisplayName = "Smoke test";
    private const string Password = "seven-crates-of-limes";

    private static int Main(string[] args)
    {
        // Hidden flag, for proving the test checks the stop: the server is told not to stop when its input closes.
        var stdinStopOff = args.Contains("--stdin-stop-off");
        var positional = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        if (positional.Count != 1)
        {
            Console.Error.WriteLine("Usage: Budgeting.Tray.Smoke <server publish folder>");
            return 2;
        }
        var serverExe = Path.GetFullPath(Path.Combine(positional[0], "Budgeting.Api.exe"));
        if (!File.Exists(serverExe))
        {
            Console.Error.WriteLine("Smoke test failed: the server's Budgeting.Api.exe is not in the folder given.");
            return 1;
        }

        // Planted first: if the server inherited this process's environment it would listen here as well or instead (a
        // Kestrel endpoint from configuration is added whatever ASPNETCORE_URLS says).
        var plantedUrl = "http://127.0.0.1:" + PlantedPort.ToString(CultureInfo.InvariantCulture);
        Environment.SetEnvironmentVariable("ASPNETCORE_URLS", plantedUrl);
        Environment.SetEnvironmentVariable("Kestrel__Endpoints__Planted__Url", plantedUrl);

        var dataFolder = Path.Combine(Path.GetTempPath(), "dosh-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataFolder);
        var output = new OutputTail(50);
        Server? server = null;
        try
        {
            RunAsync(serverExe, dataFolder, stdinStopOff, output, s => server = s).GetAwaiter().GetResult();
            Console.WriteLine("Smoke test passed.");
            return 0;
        }
        catch (Exception e)
        {
            var words = e is SmokeFailure ? e.Message : "an unexpected " + e.GetType().Name + ".";
            Console.Error.WriteLine("Smoke test failed: " + words);
            Console.Error.WriteLine("The server's last lines of output:");
            foreach (var line in output.Lines()) Console.Error.WriteLine("  " + line);
            return 1;
        }
        finally
        {
            server?.Kill();
            try { Directory.Delete(dataFolder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task RunAsync(string serverExe, string dataFolder, bool stdinStopOff, OutputTail output, Action<Server> started)
    {
        var environment = new Dictionary<string, string>(
            ServerEnvironment.For(dataFolder, ServerPort, Environment.GetEnvironmentVariable, reset: null, ServerHealth.NewProof()),
            StringComparer.Ordinal);
        if (stdinStopOff) environment["STOP_WHEN_STDIN_CLOSES"] = "false";
        // The tray creates the data folder's config folder before it starts the server (it holds the sign-in keys).
        Directory.CreateDirectory(environment["DATA_DIR"]);
        var baseAddress = new Uri("http://127.0.0.1:" + ServerPort.ToString(CultureInfo.InvariantCulture) + "/");
        var planted = new Uri("http://127.0.0.1:" + PlantedPort.ToString(CultureInfo.InvariantCulture) + "/");

        if (await AnswersAsync(baseAddress))
            throw new SmokeFailure("something already answers on port " + ServerPort.ToString(CultureInfo.InvariantCulture) + ".");

        // First start: a fresh file.
        var first = Server.Start(serverExe, environment, output);
        started(first);
        await WaitForHealthAsync(first, baseAddress, planted, environment[ServerEnvironment.HealthProofVariable]);
        Step("The server answers on its port.");

        using (var setupClient = Client(baseAddress))
        {
            var setup = await setupClient.PostAsJsonAsync("api/auth/setup",
                new { username = Username, displayName = DisplayName, password = Password });
            if (setup.StatusCode != HttpStatusCode.NoContent)
                throw new SmokeFailure("creating the first user answered " + (int)setup.StatusCode + ".");
        }
        Step("The first user was created.");

        // Kept across the restart: its session must still work on the second start (the sign-in keys were kept).
        using var signedIn = Client(baseAddress);
        await SignInAsync(signedIn);
        await ReadBudgetAsync(signedIn);
        Step("Signed in and read the budget.");

        // The server writes ahead (docs/SPEC.md 4.33): after set-up's write the log holds it, so the empty log after the
        // stop below is the clean stop's checkpoint, not a database that never wrote one.
        var wal = Path.Combine(dataFolder, "budget.db-wal");
        if (!File.Exists(wal) || new FileInfo(wal).Length == 0)
            throw new SmokeFailure("budget.db-wal is absent or empty while the server runs after a write.");
        Step("The write-ahead log holds the writes while the server runs.");

        if (await AnswersAsync(planted))
            throw new SmokeFailure("the server answers on the port planted in the starter's environment.");
        Step("Nothing answers on the planted port.");

        await StopAsync(first);
        Step("The server stopped when its input closed.");

        if (File.Exists(wal) && new FileInfo(wal).Length != 0)
            throw new SmokeFailure("budget.db-wal is not empty after the server stopped.");
        Step("The write-ahead log is absent or empty.");

        // Second start: the same file.
        var second = Server.Start(serverExe, environment, output);
        started(second);
        await WaitForHealthAsync(second, baseAddress, planted, environment[ServerEnvironment.HealthProofVariable]);
        await ReadBudgetAsync(signedIn);
        Step("Started again on the same file; the earlier session read the budget.");
        using (var client = Client(baseAddress))
        {
            await SignInAsync(client);
            await ReadBudgetAsync(client);
        }
        Step("Signed in again and read the budget.");

        await StopAsync(second);
        Step("The server stopped again when its input closed.");
    }

    private static void Step(string words) => Console.WriteLine("ok: " + words);

    /// <summary>A client with its own cookies, sending the cross-site guard header every non-GET request carries.</summary>
    private static HttpClient Client(Uri baseAddress)
    {
        var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true, AllowAutoRedirect = false };
        var client = new HttpClient(handler) { BaseAddress = baseAddress, Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.Add("X-Requested-With", "fetch");
        return client;
    }

    private static async Task SignInAsync(HttpClient client)
    {
        var login = await client.PostAsJsonAsync("api/auth/login", new { username = Username, password = Password });
        if (!login.IsSuccessStatusCode) throw new SmokeFailure("signing in answered " + (int)login.StatusCode + ".");
    }

    /// <summary>Reads this month's budget page for the budget set-up made, as the web client does.</summary>
    private static async Task ReadBudgetAsync(HttpClient client)
    {
        var list = await client.GetAsync("api/budgets");
        if (list.StatusCode != HttpStatusCode.OK) throw new SmokeFailure("listing the budgets answered " + (int)list.StatusCode + ".");
        using var budgets = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        if (budgets.RootElement.ValueKind != JsonValueKind.Array || budgets.RootElement.GetArrayLength() != 1)
            throw new SmokeFailure("the budget list is not the one budget set-up makes.");
        if (!budgets.RootElement[0].TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String
            || !Guid.TryParse(idElement.GetString(), out var budgetId))
            throw new SmokeFailure("the budget list has no budget id.");

        var month = DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var read = await client.GetAsync("api/budgets/" + budgetId.ToString("D") + "/budget/" + month);
        if (read.StatusCode != HttpStatusCode.OK) throw new SmokeFailure("reading the budget answered " + (int)read.StatusCode + ".");
        using var page = JsonDocument.Parse(await read.Content.ReadAsStringAsync());
        if (!page.RootElement.TryGetProperty("month", out var monthElement) || monthElement.ValueKind != JsonValueKind.String
            || monthElement.GetString() != month)
            throw new SmokeFailure("the budget read is not this month's.");
    }

    private static async Task WaitForHealthAsync(Server server, Uri baseAddress, Uri planted, string proof)
    {
        var deadline = DateTime.UtcNow + HealthCap;
        while (DateTime.UtcNow < deadline)
        {
            if (server.HasExited) throw new SmokeFailure("the server exited before it answered (exit code " + server.ExitCode + ").");
            // A server that took the starter's environment would answer only there, and never on its own port.
            if (await AnswersAsync(planted))
                throw new SmokeFailure("the server answers on the port planted in the starter's environment.");
            // As the tray takes it: only an answer carrying the start's proof (docs/SPEC.md 4.34).
            if (await AnswersAsync(baseAddress, proof)) return;
            await Task.Delay(500);
        }
        throw new SmokeFailure("the server did not answer its health check within 90 seconds.");
    }

    /// <summary>Whether <c>api/health</c> answers 200 at the address, carrying <paramref name="proof"/> when one is given.</summary>
    private static async Task<bool> AnswersAsync(Uri baseAddress, string? proof = null)
    {
        using var client = new HttpClient { BaseAddress = baseAddress, Timeout = TimeSpan.FromSeconds(3) };
        try
        {
            using var answer = await client.GetAsync("api/health");
            if (proof is null) return answer.StatusCode == HttpStatusCode.OK;
            return ServerHealth.IsOurs((int)answer.StatusCode,
                answer.Headers.TryGetValues(ServerHealth.ProofHeader, out var values) ? values : null, proof);
        }
        catch (HttpRequestException) { return false; }
        catch (TaskCanceledException) { return false; }
    }

    private static async Task StopAsync(Server server)
    {
        server.CloseInput();
        if (!await server.WaitForExitAsync(StopCap))
            throw new SmokeFailure("the server did not stop within 15 seconds of its input closing.");
        if (server.ExitCode != 0) throw new SmokeFailure("the server stopped with exit code " + server.ExitCode + ".");
    }
}

/// <summary>A started server: its process, with standard output and error copied into <see cref="OutputTail"/>.</summary>
internal sealed class Server
{
    private readonly Process process;

    private Server(Process process) => this.process = process;

    public static Server Start(string serverExe, IReadOnlyDictionary<string, string> environment, OutputTail output)
    {
        var process = new Process { StartInfo = ServerLaunch.StartInfo(serverExe, environment) };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) output.Add(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) output.Add(e.Data); };
        if (!process.Start()) throw new SmokeFailure("the server could not be started.");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return new Server(process);
    }

    public bool HasExited => process.HasExited;

    public int ExitCode => process.ExitCode;

    public void CloseInput() => process.StandardInput.Close();

    public async Task<bool> WaitForExitAsync(TimeSpan cap)
    {
        using var timeout = new CancellationTokenSource(cap);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return true;
        }
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>Ends the process if it still runs (the test's clean-up; never the stop being tested).</summary>
    public void Kill()
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(10_000);
            }
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}

/// <summary>The last lines of the server's output, kept for a failure's message.</summary>
internal sealed class OutputTail(int capacity)
{
    private readonly Queue<string> lines = new();
    private readonly object gate = new();

    public void Add(string line)
    {
        lock (gate)
        {
            lines.Enqueue(line);
            while (lines.Count > capacity) lines.Dequeue();
        }
    }

    public IReadOnlyList<string> Lines()
    {
        lock (gate) return lines.ToList();
    }
}
