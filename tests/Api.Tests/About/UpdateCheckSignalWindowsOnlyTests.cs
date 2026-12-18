using Budgeting.Api.About;
using Budgeting.Api.Tests.Auth;

namespace Budgeting.Api.Tests.About;

/// <summary>
/// The real check signal (docs/SPEC.md 4.36): the server sets the tray's update check event by the name the tray gave it and
/// waits for nothing. Named events exist only on Windows, so these run in the Windows job. Each test uses an account-shaped
/// name of its own, so it never reaches a real tray.
/// </summary>
public sealed class UpdateCheckSignalWindowsOnlyTests
{
    private static string UniqueName() =>
        "Local\\Dosh-update-check-S-1-99-" + Random.Shared.Next(1, int.MaxValue) + "-" + Random.Shared.Next(1, int.MaxValue);

    [WindowsFact]
    public void A_signal_sets_the_trays_check_event()
    {
        var name = UniqueName();
        using var tray = new EventWaitHandle(false, EventResetMode.AutoReset, name);

        var signal = new NamedEventCheckSignal(name);

        Assert.True(signal.Available);
        Assert.True(signal.Signal());
        Assert.True(tray.WaitOne(0));
    }

    [WindowsFact]
    public void A_signal_with_no_tray_listening_is_false_and_never_throws()
    {
        Assert.False(new NamedEventCheckSignal(UniqueName()).Signal());
    }
}
