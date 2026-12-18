using Budgeting.Api.About;
using Budgeting.Api.Tests.Auth;

namespace Budgeting.Api.Tests.About;

/// <summary>
/// The real signal (docs/SPEC.md 4.36): the server opens the tray's update event by the name the tray gave it and sets it.
/// A named event exists only on Windows, so these run in the Windows job.
/// </summary>
public class UpdateSignalWindowsOnlyTests
{
    private static string UniqueName() => "Local\\budget-test-update-" + Guid.NewGuid().ToString("N");

    [WindowsFact]
    public void Signalling_sets_the_event_the_tray_made()
    {
        var name = UniqueName();
        using var trays = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        var signal = new NamedEventUpdateSignal(name);

        Assert.True(signal.Available);
        Assert.True(signal.TrySignal());
        Assert.True(trays.WaitOne(TimeSpan.FromSeconds(5)));
    }

    [WindowsFact]
    public void With_no_tray_holding_the_event_the_signal_reaches_nobody()
    {
        var signal = new NamedEventUpdateSignal(UniqueName());

        Assert.True(signal.Available);
        Assert.False(signal.TrySignal());
    }
}
