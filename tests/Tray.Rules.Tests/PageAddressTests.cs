namespace Budgeting.Tray.Rules.Tests;

/// <summary>The address the tray opens (docs/SPEC.md 4.34 "Pages left behind"): one the browser has never seen.</summary>
public class PageAddressTests
{
    [Fact]
    public void The_address_is_the_page_at_the_servers_port_with_a_random_mark()
    {
        Assert.Matches("^http://127\\.0\\.0\\.1:47816/\\?opened=[0-9a-f]{32}$", PageAddress.New(47816));
        Assert.Equal(50, Enumerable.Range(0, 50).Select(_ => PageAddress.New(Ports.First)).Distinct().Count());
    }

    [Fact]
    public void Every_time_the_tray_opens_the_pages_the_address_is_new()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning(); // opens them once the server answers
        rig.Core.Open();
        rig.Core.Open();

        Assert.Equal(3, rig.Desktop.Opened.Distinct().Count());
        Assert.All(rig.Desktop.Opened, a => Assert.Contains("/?opened=", a, StringComparison.Ordinal));
    }

    /// <summary>The server looks for the same word, and the page takes it out of the address.</summary>
    [Fact]
    public void The_server_and_the_page_know_the_mark_by_the_same_name()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        string Read(params string[] path) => File.ReadAllText(Path.Combine([dir!.FullName, "src", .. path]));

        Assert.Contains($"OpenedQuery = \"{PageAddress.OpenedQuery}\"", Read("Api", "WebClient", "ServiceWorkerFeature.cs"), StringComparison.Ordinal);
        Assert.Contains($"OPENED_QUERY = '{PageAddress.OpenedQuery}'", Read("web", "src", "openedAddress.ts"), StringComparison.Ordinal);
    }
}
