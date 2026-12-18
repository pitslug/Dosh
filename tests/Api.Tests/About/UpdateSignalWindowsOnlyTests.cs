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

    /// <summary>The tray's side: once asked, writes <paramref name="answer"/> and sets the answered event.</summary>
    private Task Tray(EventWaitHandle ask, EventWaitHandle answered, string answer) => Task.Run(() =>
    {
        if (!ask.WaitOne(TimeSpan.FromSeconds(10))) return;
        WriteAnswer(answer);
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

    [WindowsFact]
    public async Task An_answered_event_left_from_an_earlier_request_is_not_taken_as_this_ones()
    {
        var name = UniqueName();
        using var ask = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        using var answered = new EventWaitHandle(false, EventResetMode.AutoReset, NamedEventUpdateSignal.AnsweredNameFor(name));
        answered.Set(); // a tray that answered after the server stopped waiting

        Assert.Null(await new NamedEventUpdateSignal(name, _folder, ShortWait).AskAsync(CancellationToken.None));
    }

    [WindowsFact]
    public async Task With_no_tray_holding_the_events_nobody_is_asked()
    {
        Assert.Null(await new NamedEventUpdateSignal(UniqueName(), _folder, ShortWait).AskAsync(CancellationToken.None));
    }
}
