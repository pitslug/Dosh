using System.Buffers.Binary;
using System.Net;

namespace Budgeting.Tray.Rules.Tests;

/// <summary>
/// The pages open only when no other program still holds a connection at the server's port (docs/SPEC.md 4.34 "Pages left
/// behind"): a browser sends its next request over a connection it already has, whoever is at the other end of it.
/// </summary>
public class PortConnectionsTests
{
    private const int Port = 47815;
    private const int Server = 4242;
    private const int Open = 5;
    private const int Closing = 8; // CLOSE_WAIT: the browser has closed its end

    /// <summary>One row as Windows writes it: the port in network order, then two bytes that may hold anything.</summary>
    private static byte[] Table(params (int State, int LocalPort, int RemotePort, int Process)[] rows) => Table(IPAddress.Loopback, rows);

    private static byte[] Table(IPAddress local, params (int State, int LocalPort, int RemotePort, int Process)[] rows)
    {
        var table = new byte[4 + rows.Length * 24 + 100]; // Windows' answer may be shorter than the space it was given
        BitConverter.TryWriteBytes(table, rows.Length);
        for (var i = 0; i < rows.Length; i++)
        {
            var row = table.AsSpan(4 + i * 24, 24);
            BitConverter.TryWriteBytes(row, rows[i].State);
            local.GetAddressBytes().CopyTo(row[4..]);
            BinaryPrimitives.WriteUInt16BigEndian(row[8..], (ushort)rows[i].LocalPort);
            row[10] = row[11] = 0xAB;
            IPAddress.Loopback.GetAddressBytes().CopyTo(row[12..]);
            BinaryPrimitives.WriteUInt16BigEndian(row[16..], (ushort)rows[i].RemotePort);
            row[18] = row[19] = 0xCD;
            BitConverter.TryWriteBytes(row[20..], rows[i].Process);
        }
        return table;
    }

    [Fact]
    public void A_browsers_connections_to_the_server_are_not_held_elsewhere() =>
        Assert.False(PortConnections.HeldElsewhere(Table((Open, Port, 50001, Server), (Open, 50001, Port, 77)), Port, Server));

    [Fact]
    public void An_open_connection_at_the_port_in_another_program_is_held_elsewhere_whichever_row_it_is() =>
        Assert.True(PortConnections.HeldElsewhere(Table((Open, Port, 50001, Server), (Open, 50002, Port, 77), (Open, Port, 50002, 666)), Port, Server));

    [Fact]
    public void One_the_browser_has_closed_is_not() =>
        Assert.False(PortConnections.HeldElsewhere(Table((Closing, Port, 50002, 666)), Port, Server));

    [Fact]
    public void Another_programs_connection_at_another_port_is_not() =>
        Assert.False(PortConnections.HeldElsewhere(Table((Open, Port + 1, 50002, 666)), Port, Server));

    // Windows lets another program have the port at the PC's other addresses beside the server's 127.0.0.1 (a file-sharing
    // program, say): nobody asks for the pages there, and closing the browser would not end it.
    [Theory]
    [InlineData("192.168.1.20")]
    [InlineData("127.0.0.2")]
    public void Another_programs_connection_at_another_address_is_not(string local) =>
        Assert.False(PortConnections.HeldElsewhere(Table(IPAddress.Parse(local), (Open, Port, 50002, 666)), Port, Server));

    [Fact]
    public void An_empty_table_is_not() => Assert.False(PortConnections.HeldElsewhere(Table(), Port, Server));

    [Fact]
    public void While_another_program_holds_one_the_tray_opens_nothing_and_says_what_to_do()
    {
        using var rig = TrayRig.Settled();
        rig.Desktop.HoldingPort = [666];

        rig.BeginRunning();

        Assert.Empty(rig.Desktop.Opened);
        Assert.Equal([rig.Words(TrayWords.PortHeldElsewhere)], rig.Desktop.Notices);
        Assert.Equal([(Ports.First, rig.Run.Id)], rig.Desktop.HoldersAsked);

        // Asked by a press: a question of its own, because Windows may show no notification.
        rig.Core.Open();
        Assert.Empty(rig.Desktop.Opened);
        Assert.Single(rig.Desktop.Notices);
        Assert.Equal([rig.Words(TrayWords.PortHeldElsewhere)], rig.Dialogs.Told);

        rig.Desktop.HoldingPort = [];
        rig.Core.Open();
        Assert.Single(rig.Desktop.Opened);
    }

    [Fact]
    public void Open_pressed_again_while_the_message_shows_opens_no_second_one()
    {
        using var rig = TrayRig.Settled();
        rig.BeginRunning();
        rig.Desktop.HoldingPort = [666];
        rig.Desktop.Notices.Clear();
        rig.Dialogs.WhileTelling = () =>
        {
            rig.Dialogs.WhileTelling = null;
            rig.Core.Open();
        };

        rig.Core.Open();

        Assert.Single(rig.Dialogs.Told);
        Assert.Equal([rig.Words(TrayWords.PortHeldElsewhere)], rig.Desktop.Notices);
    }

    [Fact]
    public void When_Windows_does_not_say_the_pages_open()
    {
        using var rig = TrayRig.Settled();
        rig.Desktop.HoldingPort = null;

        rig.BeginRunning();

        Assert.Single(rig.Desktop.Opened);
        Assert.Contains("Windows did not say who holds connections at the server's port.", rig.Log.Lines);
    }
}
