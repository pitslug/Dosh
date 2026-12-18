using Budgeting.Api.About;
using Budgeting.Api.Tests.Auth;

namespace Budgeting.Api.Tests.About;

/// <summary>
/// The real signal (docs/SPEC.md 4.36): the server sets the tray's update event by the name the tray gave it and waits for
/// the tray's update-accepted event. Named events exist only on Windows, so these run in the Windows job. Each test uses an
/// account-shaped name of its own, so it never reaches a real tray.
/// </summary>
public class UpdateSignalWindowsOnlyTests
{
    private static string UniqueName() => "Local\\Dosh-update-S-1-99-" + Random.Shared.Next(1, int.MaxValue) + "-" + Random.Shared.Next(1, int.MaxValue);

    private static readonly TimeSpan ShortWait = TimeSpan.FromMilliseconds(300);

    [WindowsFact]
    public async Task A_tray_that_takes_the_request_is_answered_true()
    {
        var name = UniqueName();
        using var ask = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        using var accepted = new EventWaitHandle(false, EventResetMode.AutoReset, NamedEventUpdateSignal.AcceptedNameFor(name));
        // The tray's side: takes the request as soon as it is set.
        var tray = Task.Run(() => { if (ask.WaitOne(TimeSpan.FromSeconds(10))) accepted.Set(); });

        Assert.True(await new NamedEventUpdateSignal(name, TimeSpan.FromSeconds(10)).AskAsync(CancellationToken.None));
        await tray;
    }

    [WindowsFact]
    public async Task A_tray_that_does_not_take_it_is_answered_false_after_the_wait()
    {
        var name = UniqueName();
        using var ask = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        using var accepted = new EventWaitHandle(false, EventResetMode.AutoReset, NamedEventUpdateSignal.AcceptedNameFor(name));

        Assert.False(await new NamedEventUpdateSignal(name, ShortWait).AskAsync(CancellationToken.None));
        Assert.True(ask.WaitOne(0)); // it was asked
    }

    [WindowsFact]
    public async Task An_acceptance_left_from_an_earlier_request_is_not_taken_as_this_ones()
    {
        var name = UniqueName();
        using var ask = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        using var accepted = new EventWaitHandle(false, EventResetMode.AutoReset, NamedEventUpdateSignal.AcceptedNameFor(name));
        accepted.Set(); // a tray that took a request after the server stopped waiting for it

        Assert.False(await new NamedEventUpdateSignal(name, ShortWait).AskAsync(CancellationToken.None));
    }

    [WindowsFact]
    public async Task With_no_tray_holding_the_events_nobody_is_asked()
    {
        Assert.False(await new NamedEventUpdateSignal(UniqueName(), ShortWait).AskAsync(CancellationToken.None));
    }
}
