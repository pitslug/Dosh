using System.Text;
using Budgeting.Api.About;
using Budgeting.Api.Tests.Auth;

namespace Budgeting.Api.Tests.About;

/// <summary>
/// The real signal (docs/SPEC.md 4.36): the server sets the tray's update event by the name the tray gave it, waits for the
/// tray's update-answered event, and reads the answer the tray wrote. Named events exist only on Windows, so these run in
/// the Windows job. Each test uses an account-shaped name and a folder of its own, so it never reaches a real tray.
/// </summary>
public sealed class UpdateSignalWindowsOnlyTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "update-signal-" + Guid.NewGuid().ToString("N"));

    public UpdateSignalWindowsOnlyTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static string UniqueName() => "Local\\Dosh-update-S-1-99-" + Random.Shared.Next(1, int.MaxValue) + "-" + Random.Shared.Next(1, int.MaxValue);

    private static readonly TimeSpan ShortWait = TimeSpan.FromMilliseconds(300);

    private void WriteAnswer(string text) => File.WriteAllText(Path.Combine(_folder, TrayAnswerFile.FileName), text, new UTF8Encoding(false));

    /// <summary>
    /// The tray's side: once asked, reads the server's request id, waits <paramref name="delay"/>, writes
    /// <paramref name="answer"/> with that id (or <paramref name="otherId"/>) and sets the answered event.
    /// </summary>
    private Task Tray(EventWaitHandle ask, EventWaitHandle answered, string answer, TimeSpan delay = default, string? otherId = null) => Task.Run(async () =>
    {
        if (!ask.WaitOne(TimeSpan.FromSeconds(10))) return;
        var id = otherId ?? File.ReadAllText(Path.Combine(_folder, TrayAnswerFile.RequestFileName)).Trim();
        if (delay > TimeSpan.Zero) await Task.Delay(delay);
        WriteAnswer(answer.Replace("}", ",\"request\":\"" + id + "\"}"));
        answered.Set();
    });

    [WindowsFact]
    public async Task A_tray_that_takes_the_request_answers_with_the_version_it_installs()
    {
        var name = UniqueName();
        using var ask = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        using var answered = new EventWaitHandle(false, EventResetMode.AutoReset, NamedEventUpdateSignal.AnsweredNameFor(name));
        var tray = Tray(ask, answered, "{\"answer\":\"taken\",\"version\":\"1.0.2\"}");

        var answer = await new NamedEventUpdateSignal(name, _folder, TimeSpan.FromSeconds(10)).AskAsync(CancellationToken.None);
        await tray;

        Assert.Equal(TrayAnswer.Taken("1.0.2"), answer);
    }

    [WindowsFact]
    public async Task A_tray_that_is_checking_answers_so()
    {
        var name = UniqueName();
        using var ask = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        using var answered = new EventWaitHandle(false, EventResetMode.AutoReset, NamedEventUpdateSignal.AnsweredNameFor(name));
        var tray = Tray(ask, answered, "{\"answer\":\"checking\"}");

        var answer = await new NamedEventUpdateSignal(name, _folder, TimeSpan.FromSeconds(10)).AskAsync(CancellationToken.None);
        await tray;

        Assert.Equal(TrayAnswer.CheckingNow, answer);
    }

    [WindowsFact]
    public async Task A_tray_that_gives_no_answer_is_no_answer_after_the_wait_and_an_old_answer_file_is_not_read()
    {
        var name = UniqueName();
        using var ask = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        using var answered = new EventWaitHandle(false, EventResetMode.AutoReset, NamedEventUpdateSignal.AnsweredNameFor(name));
        WriteAnswer("{\"answer\":\"taken\",\"version\":\"1.0.1\"}"); // left by an earlier request

        Assert.Null(await new NamedEventUpdateSignal(name, _folder, ShortWait).AskAsync(CancellationToken.None));
        Assert.True(ask.WaitOne(0)); // it was asked
        Assert.False(File.Exists(Path.Combine(_folder, TrayAnswerFile.FileName)));
    }

    // Without the drop, the left-over event ends the wait at once and the answer, not yet written, reads as none.
    [WindowsFact]
    public async Task An_answered_event_left_from_an_earlier_request_is_not_taken_as_this_ones()
    {
        var name = UniqueName();
        using var ask = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        using var answered = new EventWaitHandle(false, EventResetMode.AutoReset, NamedEventUpdateSignal.AnsweredNameFor(name));
        answered.Set(); // a tray that answered after the server stopped waiting
        var tray = Tray(ask, answered, "{\"answer\":\"taken\",\"version\":\"1.0.2\"}", delay: TimeSpan.FromMilliseconds(200));

        var answer = await new NamedEventUpdateSignal(name, _folder, TimeSpan.FromSeconds(10)).AskAsync(CancellationToken.None);
        await tray;

        Assert.Equal(TrayAnswer.Taken("1.0.2"), answer);
    }

    [WindowsFact]
    public async Task An_answer_carrying_another_requests_id_is_no_answer()
    {
        var name = UniqueName();
        using var ask = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        using var answered = new EventWaitHandle(false, EventResetMode.AutoReset, NamedEventUpdateSignal.AnsweredNameFor(name));
        var tray = Tray(ask, answered, "{\"answer\":\"taken\",\"version\":\"1.0.2\"}", otherId: "ffffffffffffffffffffffffffffffff");

        var answer = await new NamedEventUpdateSignal(name, _folder, TimeSpan.FromSeconds(10)).AskAsync(CancellationToken.None);
        await tray;

        Assert.Null(answer);
    }

    // A request already cancelled (the person left before their turn came) asks the tray nothing and touches no file: an
    // answer left there stays, and no request id is written.
    [WindowsFact]
    public async Task A_request_cancelled_before_the_ask_is_no_answer_asks_nothing_touches_no_file_and_does_not_throw()
    {
        var name = UniqueName();
        using var ask = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        using var answered = new EventWaitHandle(false, EventResetMode.AutoReset, NamedEventUpdateSignal.AnsweredNameFor(name));
        WriteAnswer("{\"answer\":\"checking\"}");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Null(await new NamedEventUpdateSignal(name, _folder, TimeSpan.FromSeconds(10)).AskAsync(cancelled.Token));
        Assert.False(ask.WaitOne(0));
        Assert.True(File.Exists(Path.Combine(_folder, TrayAnswerFile.FileName)));
        Assert.False(File.Exists(Path.Combine(_folder, TrayAnswerFile.RequestFileName)));
    }

    // Once the tray is asked the exchange runs to its end whatever becomes of the request: a cancel after the ask does not
    // withdraw it, and the tray's answer is still read (the caller holds Install's gate until then; review, 19 December 2026).
    [WindowsFact]
    public async Task A_request_cancelled_after_the_ask_still_reads_the_trays_answer()
    {
        var name = UniqueName();
        using var ask = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        using var answered = new EventWaitHandle(false, EventResetMode.AutoReset, NamedEventUpdateSignal.AnsweredNameFor(name));
        using var cancelled = new CancellationTokenSource();
        var asking = new NamedEventUpdateSignal(name, _folder, TimeSpan.FromSeconds(30)).AskAsync(cancelled.Token);
        Assert.True(ask.WaitOne(TimeSpan.FromSeconds(30))); // asked: the server now waits for the answer
        var id = File.ReadAllText(Path.Combine(_folder, TrayAnswerFile.RequestFileName)).Trim();

        cancelled.Cancel();
        // Still waiting for the tray after the cancel: the cancel did not end the exchange.
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.False(asking.IsCompleted);
        WriteAnswer("{\"answer\":\"taken\",\"version\":\"1.0.2\",\"request\":\"" + id + "\"}");
        answered.Set();

        Assert.Equal(TrayAnswer.Taken("1.0.2"), await asking.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    // The server retries its one read once when the file is held at that moment (the tray's rename, an antivirus scan).
    [WindowsFact]
    public async Task An_answer_file_held_for_a_moment_is_read_on_the_retry()
    {
        const string id = "0123456789abcdef0123456789abcdef";
        WriteAnswer("{\"answer\":\"taken\",\"version\":\"1.0.2\",\"request\":\"" + id + "\"}");
        var held = new FileStream(Path.Combine(_folder, TrayAnswerFile.FileName), FileMode.Open, FileAccess.Read, FileShare.None);
        var reading = TrayAnswerFile.ReadAsync(_folder, id);
        await Task.Delay(20);
        await held.DisposeAsync();

        Assert.Equal(TrayAnswer.Taken("1.0.2"), await reading);
    }

    [WindowsFact]
    public async Task With_no_tray_holding_the_events_nobody_is_asked()
    {
        Assert.Null(await new NamedEventUpdateSignal(UniqueName(), _folder, ShortWait).AskAsync(CancellationToken.None));
    }
}
