using System.Net;
using System.Net.Sockets;
using Budgeting.Api.SameAccount;

namespace Budgeting.Api.Tests.SameAccount;

/// <summary>Who the Windows app answers (docs/SPEC.md 4.34 "This Windows account only"), over a made-up Windows.</summary>
public class SameAccountRuleTests
{
    private static readonly IPEndPoint Client = new(IPAddress.Loopback, 50001);
    private static readonly IPEndPoint Server = new(IPAddress.Loopback, 47815);

    private static bool Accepts(FakePeers peers, EndPoint? remote = null, EndPoint? local = null) =>
        new SameAccountRule(peers).Accepts(remote ?? Client, local ?? Server);

    [Fact]
    public void A_program_of_this_account_is_answered() => Assert.True(Accepts(new FakePeers()));

    [Fact]
    public void A_program_of_another_account_is_refused() =>
        Assert.False(Accepts(new FakePeers { AccountSid = FakePeers.SomeoneElse }));

    [Fact]
    public void The_clients_end_is_looked_for_not_this_servers()
    {
        var peers = new FakePeers();

        Accepts(peers);

        Assert.All(peers.Asked, asked => Assert.Equal((Client, Server), asked));
        Assert.NotEmpty(peers.Asked);
    }

    [Fact]
    public void An_IPv4_address_written_as_IPv6_is_looked_for_as_IPv4()
    {
        var peers = new FakePeers();

        Accepts(peers, new IPEndPoint(IPAddress.Loopback.MapToIPv6(), 50001), new IPEndPoint(IPAddress.Loopback.MapToIPv6(), 47815));

        Assert.Equal((Client, Server), peers.Asked[0]);
    }

    [Fact]
    public void A_connection_no_process_holds_is_refused() => Assert.False(Accepts(new FakePeers { ProcessId = null }));

    [Theory]
    [InlineData(0)] // the idle process: Windows' answer for an end nobody holds any more
    [InlineData(4)] // the kernel
    public void A_connection_Windows_itself_holds_is_refused(int processId) => Assert.False(Accepts(new FakePeers { ProcessId = processId }));

    [Fact]
    public void A_program_that_has_gone_is_refused() => Assert.False(Accepts(new FakePeers { ProgramExists = false }));

    [Fact]
    public void A_program_whose_account_cannot_be_told_is_refused() => Assert.False(Accepts(new FakePeers { AccountSid = null }));

    [Fact]
    public void Nothing_is_answered_when_this_servers_own_account_cannot_be_told() =>
        Assert.False(Accepts(new FakePeers { OwnAccountSid = null, AccountSid = null }));

    [Theory]
    [InlineData(4243)]
    [InlineData(null)]
    public void A_connection_that_has_changed_hands_while_its_program_was_looked_at_is_refused(int? later) =>
        Assert.False(Accepts(new FakePeers { LaterProcessId = () => later }));

    [Fact]
    public void The_connection_is_read_again_while_the_program_is_still_held_and_it_is_let_go_afterwards()
    {
        var peers = new FakePeers();

        Accepts(peers);

        Assert.Equal([false, true], peers.HeldAtRead);
        Assert.Equal(0, peers.Held);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(SameAccountRule.SystemSid)]
    public void An_installed_service_running_as_SYSTEM_is_answered(string? sid) =>
        Assert.True(Accepts(new FakePeers { AccountSid = sid, InstalledSystemService = true }));

    [Fact]
    public void SYSTEM_that_is_no_installed_service_is_refused() =>
        Assert.False(Accepts(new FakePeers { AccountSid = SameAccountRule.SystemSid }));

    [Fact]
    public void An_installed_service_whose_connection_has_changed_hands_is_refused() =>
        Assert.False(Accepts(new FakePeers { AccountSid = null, InstalledSystemService = true, LaterProcessId = () => 9 }));

    [Theory]
    [InlineData("S-1-5-19")] // LocalService
    [InlineData("S-1-5-20")] // NetworkService
    [InlineData(FakePeers.SomeoneElse)]
    public void A_program_known_to_run_under_another_account_is_never_taken_for_SYSTEM(string sid) =>
        Assert.False(Accepts(new FakePeers { AccountSid = sid, InstalledSystemService = true }));

    [Fact]
    public void A_connection_that_is_not_over_TCP_is_refused()
    {
        var rule = new SameAccountRule(new FakePeers());

        Assert.False(rule.Accepts(new UnixDomainSocketEndPoint("a"), Server));
        Assert.False(rule.Accepts(Client, null));
        Assert.False(rule.Accepts(null, Server));
    }

    [Fact]
    public void A_look_that_fails_refuses() =>
        Assert.False(Accepts(new FakePeers { Throws = new InvalidOperationException() }));
}
