using System.ComponentModel;

namespace Budgeting.Tray.Rules.Tests;

/// <summary>
/// The tray's one thread, as a queue the test pumps: everything the core posts, and every await's continuation, runs only
/// when the test calls <see cref="Pump"/>, in order, on the test's own thread.
/// </summary>
public sealed class TrayThread : SynchronizationContext, ITrayThread
{
    private readonly Queue<(SendOrPostCallback Callback, object? State)> queue = new();

    public override void Post(SendOrPostCallback d, object? state)
    {
        lock (queue) queue.Enqueue((d, state));
    }

    public override void Send(SendOrPostCallback d, object? state) => d(state);

    /// <summary>How many times the core posted (its <see cref="ITrayThread"/> calls; an await's continuation is not counted).</summary>
    public int CorePosts { get; private set; }

    public void Post(Action action)
    {
        CorePosts++;
        Post(_ => action(), null);
    }

    /// <summary>Runs everything queued, and everything that queues, until nothing is left.</summary>
    public void Pump()
    {
        for (var i = 0; i < 100_000; i++)
        {
            (SendOrPostCallback Callback, object? State) next;
            lock (queue)
            {
                if (queue.Count == 0) return;
                next = queue.Dequeue();
            }
            next.Callback(next.State);
        }
        throw new InvalidOperationException("The tray's thread never went quiet.");
    }
}

/// <summary>The server: each start is a <see cref="FakeRun"/> the test makes answer, hang, exit or stop.</summary>
public sealed class FakeServer : IServerLauncher
{
    public List<FakeRun> Runs { get; } = [];

    /// <summary>Thrown by the next start, as Windows does when the executable cannot be started.</summary>
    public Exception? FailNextStart { get; set; }

    /// <summary>Called as a run starts, before the tray waits for it (a reset's test writes the outcome here).</summary>
    public Action<FakeRun>? OnStart { get; set; }

    public IServerRun Start(IReadOnlyDictionary<string, string> environment, Action<IServerRun, int> exitedOnItsOwn)
    {
        if (FailNextStart is { } fail)
        {
            FailNextStart = null;
            throw fail;
        }
        var run = new FakeRun(Runs.Count + 100, environment, exitedOnItsOwn);
        Runs.Add(run);
        OnStart?.Invoke(run);
        return run;
    }
}

public sealed class FakeRun(int id, IReadOnlyDictionary<string, string> environment, Action<IServerRun, int> exitedOnItsOwn)
    : IServerRun
{
    private readonly TaskCompletionSource<bool> health = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<TaskCompletionSource<bool>> heldStops = [];
    private Action? slow;
    private bool stopAsked;

    public int Id => id;

    public IReadOnlyDictionary<string, string> Environment => environment;

    public bool HasExited { get; private set; }

    public bool Disposed { get; private set; }

    public int Port { get; private set; }

    /// <summary>The health proof the tray waits for (<see cref="ServerEnvironment.HealthProofVariable"/>).</summary>
    public string? Proof { get; private set; }

    /// <summary>The waits of the stops asked off the tray's thread (Quit, Restart to update, a reset's).</summary>
    public List<TimeSpan> Stops { get; } = [];

    /// <summary>The waits of the stops asked on the tray's thread (Windows ending the session).</summary>
    public List<TimeSpan> StopsOnTheThread { get; } = [];

    /// <summary>A stop is held until <see cref="ReleaseStops"/>.</summary>
    public bool HoldStops { get; set; }

    public Task<bool> WaitForHealthAsync(int port, string proof, Action slow)
    {
        Port = port;
        Proof = proof;
        this.slow = slow;
        return health.Task;
    }

    /// <summary><c>/api/health</c> answers.</summary>
    public void Answer() => health.TrySetResult(true);

    /// <summary>30 seconds pass with no answer.</summary>
    public void Slow() => slow!();

    /// <summary>The process ends with no stop asked: the exit is reported, and the health wait ends unanswered.</summary>
    public void ExitOnItsOwn(int code)
    {
        HasExited = true;
        if (!stopAsked) exitedOnItsOwn(this, code);
        health.TrySetResult(false);
    }

    public Task<bool> StopAsync(TimeSpan wait)
    {
        Stops.Add(wait);
        stopAsked = true;
        if (HoldStops)
        {
            var held = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            heldStops.Add(held);
            return held.Task;
        }
        End();
        return Task.FromResult(true);
    }

    public bool Stop(TimeSpan wait)
    {
        StopsOnTheThread.Add(wait);
        stopAsked = true;
        End();
        return true;
    }

    public void ReleaseStops()
    {
        End();
        foreach (var held in heldStops) held.TrySetResult(true);
        heldStops.Clear();
    }

    private void End()
    {
        HasExited = true;
        health.TrySetResult(false);
    }

    public void Dispose() => Disposed = true;
}

/// <summary>Velopack: a check and a download the test can hold, answer or fail, and the applies asked of it.</summary>
public sealed class FakeReleases : IReleaseSource
{
    private readonly List<TaskCompletionSource<IFoundUpdate?>> heldChecks = [];
    private TaskCompletionSource? heldDownload;

    /// <summary>What a check finds; null for nothing newer.</summary>
    public string? Newer { get; set; }

    public bool HoldChecks { get; set; }

    public bool HoldDownloads { get; set; }

    /// <summary>Thrown by the next check, at once (not from its task).</summary>
    public Exception? FailNextCheck { get; set; }

    public Exception? FailDownloads { get; set; }

    public Exception? FailApplies { get; set; }

    public int Checks { get; private set; }

    public List<CancellationToken> DownloadTokens { get; } = [];

    public List<(string Version, bool Restart)> Applies { get; } = [];

    public IReadyUpdate? PendingRestart { get; set; }

    public Task<IFoundUpdate?> CheckForUpdatesAsync()
    {
        Checks++;
        if (FailNextCheck is { } fail)
        {
            FailNextCheck = null;
            throw fail;
        }
        if (HoldChecks)
        {
            // Completed inside a delivery the tray's thread runs (Deliver), so what follows runs there, in order: an
            // asynchronous completion would send Task.WaitAsync's own continuation to the thread pool, out of the pump's reach.
            var held = new TaskCompletionSource<IFoundUpdate?>();
            heldChecks.Add(held);
            return held.Task;
        }
        return Task.FromResult(Answer());
    }

    private IFoundUpdate? Answer() => Newer is { } version ? new Found(version) : null;

    /// <summary>How a held answer arrives: the rig posts it to the tray's thread, as a late answer would come.</summary>
    public Action<Action> Deliver { get; set; } = action => action();

    /// <summary>Answers every held check with <see cref="Newer"/>.</summary>
    public void ReleaseChecks()
    {
        HoldChecks = false;
        var answer = Answer();
        var held = heldChecks.ToList();
        heldChecks.Clear();
        Deliver(() =>
        {
            foreach (var check in held) check.TrySetResult(answer);
        });
    }

    public Task DownloadAsync(IFoundUpdate found, CancellationToken token)
    {
        DownloadTokens.Add(token);
        if (FailDownloads is { } fail) return Task.FromException(fail);
        if (!HoldDownloads) return Task.CompletedTask;
        heldDownload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // As Velopack does: the download ends when its token is cancelled.
        token.Register(() => heldDownload.TrySetCanceled(token));
        return heldDownload.Task;
    }

    public void ReleaseDownload() => heldDownload?.TrySetResult();

    public void Apply(IReadyUpdate ready, bool restart)
    {
        Applies.Add((ready.Version, restart));
        if (FailApplies is { } fail) throw fail;
    }

    private sealed record Found(string Version) : IFoundUpdate
    {
        public IReadyUpdate Target => new Ready(Version);
    }

    public sealed record Ready(string Version) : IReadyUpdate;
}

/// <summary>The tray's questions: each answers as the test says, and may act meanwhile as a person under a modal could.</summary>
public sealed class FakeDialogs : ITrayDialogs
{
    public Func<int, PortChoice> Port { get; set; } = _ => PortChoice.Closed;

    public Func<string, IReadOnlyList<string>, int> Question { get; set; } = (_, _) => -1;

    public Func<string?, string?> Folder { get; set; } = _ => null;

    public Func<Func<string?>, ResetRequest?> Reset { get; set; } = _ => null;

    public List<int> PortsAsked { get; } = [];

    public List<(string Text, IReadOnlyList<string> Buttons)> Questions { get; } = [];

    public List<string?> FoldersAsked { get; } = [];

    public int ResetsAsked { get; private set; }

    public List<string> Told { get; } = [];

    public int ClosedAll { get; private set; }

    public PortChoice AskPort(int port)
    {
        PortsAsked.Add(port);
        return Port(port);
    }

    public int Ask(string text, IReadOnlyList<string> buttons)
    {
        Questions.Add((text, buttons));
        return Question(text, buttons);
    }

    public string? ChooseFolder(string? startAt)
    {
        FoldersAsked.Add(startAt);
        return Folder(startAt);
    }

    public ResetRequest? AskReset(Func<string?> refuseNow)
    {
        ResetsAsked++;
        return Reset(refuseNow);
    }

    /// <summary>Runs while a <see cref="Tell"/> is on screen.</summary>
    public Action? WhileTelling { get; set; }

    public void Tell(string text)
    {
        Told.Add(text);
        WhileTelling?.Invoke();
    }

    public void CloseAll() => ClosedAll++;
}

public sealed class FakeDesktop(string? documents) : ITrayDesktop
{
    public HashSet<int> Taken { get; } = [];

    public List<string> Notices { get; } = [];

    /// <summary>The port of each address opened.</summary>
    public IEnumerable<int> Browser => Opened.Select(a => new Uri(a).Port);

    public List<string> Opened { get; } = [];

    public MenuState? Menu { get; private set; }

    public TrayLook Look { get; private set; } = TrayLook.Running;

    public string? IconText { get; private set; }

    public bool Closed { get; private set; }

    public string? DocumentsFolder => documents;

    public void ShowIcon(TrayLook look, string text)
    {
        Look = look;
        IconText = text;
    }

    public int Draws { get; private set; }

    public void Draw(MenuState menu)
    {
        Menu = menu;
        Draws++;
    }

    public void Notify(string text) => Notices.Add(text);

    public void OpenBrowser(string address) => Opened.Add(address);

    /// <summary>How many update requests the tray answered (it set the update-answered event).</summary>
    public int UpdateRequestsAnswered { get; private set; }

    public void UpdateRequestAnswered() => UpdateRequestsAnswered++;

    public bool PortIsFree(int port) => !Taken.Contains(port);

    /// <summary>The processes other than the server holding a connection at a port, or null when Windows does not say.</summary>
    public HashSet<int>? HoldingPort { get; set; } = [];

    /// <summary>Each question of <see cref="PortHeldElsewhere"/>: the port and the server's process.</summary>
    public List<(int Port, int Server)> HoldersAsked { get; } = [];

    public bool PortHeldElsewhere(int port, int serverProcess)
    {
        HoldersAsked.Add((port, serverProcess));
        return (HoldingPort ?? throw new System.ComponentModel.Win32Exception()).Any(p => p != serverProcess);
    }

    public void Close() => Closed = true;

    /// <summary>Each call of <see cref="ITrayDesktop.TakeOpenRequests"/>, in order.</summary>
    public List<bool> OpenRequests { get; } = [];

    public void TakeOpenRequests(bool take) => OpenRequests.Add(take);
}

public sealed class FakeCopier : IBackupCopier
{
    private readonly List<TaskCompletionSource<bool>> held = [];

    public List<string> Folders { get; } = [];

    public bool Result { get; set; } = true;

    public bool Hold { get; set; }

    public Task<bool> CopyAsync(string folder, string installId)
    {
        Folders.Add(folder);
        if (!Hold) return Task.FromResult(Result);
        var copy = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        held.Add(copy);
        return copy.Task;
    }

    public void Release(bool saved)
    {
        Hold = false;
        foreach (var copy in held) copy.TrySetResult(saved);
        held.Clear();
    }
}

public sealed class FakeLog : ITrayLog
{
    public List<string> Lines { get; } = [];

    public int Prunes { get; private set; }

    public void Write(string line)
    {
        lock (Lines) Lines.Add(line);
    }

    public void Prune() => Prunes++;
}

/// <summary>
/// A tray core with every port faked, on a data folder of its own, its thread the test's (<see cref="TrayThread"/>).
/// </summary>
public sealed class TrayRig : IDisposable
{
    public const string DisplayName = "Dosh";
    public const string InstallId = "0123abcd";
    public static readonly DateTimeOffset StartTime = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private readonly SynchronizationContext? previous;

    public TrayRig(bool atSignIn = false, bool checksOff = false, Func<DesktopSettings, DesktopSettings>? settings = null,
        bool noDocuments = false, bool noBrowser = false, string? updateEventName = null, string? checkEventName = null)
    {
        previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(Thread);
        ConfigFolder = Path.Combine(Folder.Path, "config");
        Directory.CreateDirectory(ConfigFolder);
        Documents = noDocuments ? null : Path.Combine(Folder.Path, "Documents");
        Desktop = new FakeDesktop(Documents);
        SettingsFile = new DesktopSettingsStore(Path.Combine(Folder.Path, DesktopSettingsFile.FileName));
        var change = settings ?? (s => s);
        SettingsFile.Update(s => change(s with { InstallId = InstallId }));
        // Through the context, not ITrayThread, so CorePosts counts only the core's own posts.
        Releases.Deliver = action => Thread.Post(_ => action(), null);
        Updates = checksOff ? new NoUpdates() : new TrayUpdates(Releases, ConfigFolder, Log, Clock);
        Core = new TrayCore(new TrayOptions(DisplayName, Folder.Path, atSignIn) { NoBrowser = noBrowser, UpdateEventName = updateEventName, UpdateCheckEventName = checkEventName },
            new TrayPorts(Server, Updates, Copier, Dialogs, Desktop, SettingsFile, Log, Thread, Clock, _ => null));
    }

    /// <summary>A start with the port stored and the first start's question already answered.</summary>
    public static TrayRig Settled(bool atSignIn = false, bool checksOff = false,
        Func<DesktopSettings, DesktopSettings>? settings = null, bool noBrowser = false, string? updateEventName = null,
        string? checkEventName = null)
    {
        var change = settings ?? (s => s);
        return new TrayRig(atSignIn, checksOff, s => change(s with { Port = Ports.First, FirstStartDone = true }),
            noBrowser: noBrowser, updateEventName: updateEventName, checkEventName: checkEventName);
    }

    public TestFolder Folder { get; } = new();
    public string ConfigFolder { get; }
    public string? Documents { get; }
    public StepClock Clock { get; } = new(StartTime);
    public TrayThread Thread { get; } = new();
    public FakeServer Server { get; } = new();
    public FakeReleases Releases { get; } = new();
    public FakeDialogs Dialogs { get; } = new();
    public FakeDesktop Desktop { get; }
    public FakeLog Log { get; } = new();
    public FakeCopier Copier { get; } = new();
    public DesktopSettingsStore SettingsFile { get; }
    public IUpdates Updates { get; }
    public TrayCore Core { get; }

    public DesktopSettings Settings => SettingsFile.Read();

    public MenuState Menu => Desktop.Menu ?? throw new InvalidOperationException("The menu was never drawn.");

    public FakeRun Run => Server.Runs[^1];

    public string Words(string format) => string.Format(format, DisplayName);

    /// <summary>The tray starts: its first posts (the server's start, the first update check) run.</summary>
    public void Begin()
    {
        Core.Start();
        Pump();
    }

    /// <summary>Starts and has the server answer.</summary>
    public void BeginRunning()
    {
        Begin();
        Run.Answer();
        Pump();
    }

    public void Pump() => Thread.Pump();

    public void Dispose()
    {
        SynchronizationContext.SetSynchronizationContext(previous);
        Folder.Dispose();
    }

    /// <summary>What Windows throws when a program cannot be started.</summary>
    public static Exception CannotStart() => new Win32Exception(2);
}
