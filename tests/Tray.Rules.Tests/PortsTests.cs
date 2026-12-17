namespace Budgeting.Tray.Rules.Tests;

public class PortsTests
{
    [Fact]
    public void The_range_is_47815_to_47835()
    {
        Assert.Equal(47815, Ports.First);
        Assert.Equal(47835, Ports.Last);
    }

    [Fact]
    public void The_first_free_port_is_the_first_of_the_range_when_all_are_free()
    {
        Assert.Equal(47815, Ports.FirstFree(_ => true));
    }

    [Fact]
    public void The_first_free_port_skips_taken_ones()
    {
        var taken = new HashSet<int> { 47815, 47816, 47818 };
        Assert.Equal(47817, Ports.FirstFree(p => !taken.Contains(p)));
    }

    [Fact]
    public void Every_port_of_the_range_is_asked_and_none_outside_it()
    {
        var asked = new List<int>();
        Assert.Null(Ports.FirstFree(p => { asked.Add(p); return false; }));
        Assert.Equal(Enumerable.Range(47815, 21), asked);
    }

    [Fact]
    public void Another_port_is_the_next_free_one_after_the_current()
    {
        Assert.Equal(47816, Ports.NextFree(47815, _ => true));
        Assert.Equal(47820, Ports.NextFree(47815, p => p >= 47820));
    }

    [Fact]
    public void Another_port_wraps_from_the_end_of_the_range()
    {
        Assert.Equal(47815, Ports.NextFree(47835, _ => true));
        Assert.Equal(47817, Ports.NextFree(47830, p => p == 47817 || p == 47830));
    }

    [Fact]
    public void Another_port_is_never_the_current_one()
    {
        Assert.Null(Ports.NextFree(47820, p => p == 47820));
        Assert.Null(Ports.NextFree(47815, _ => false));
    }

    [Fact]
    public void Another_port_from_a_stored_port_outside_the_range_is_the_first_free_one()
    {
        Assert.Equal(47815, Ports.NextFree(50000, _ => true));
        Assert.Equal(47816, Ports.NextFree(50000, p => p != 47815));
    }
}
