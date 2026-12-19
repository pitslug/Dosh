namespace Budgeting.Tray.Rules.Tests;

public class OneAtATimeTests
{
    [Fact]
    public void A_call_while_one_runs_gets_that_run_and_starts_nothing()
    {
        var hold = new TaskCompletionSource<int>();
        var once = new OneAtATime<int>();
        var starts = 0;
        var first = once.Run(() => { starts++; return hold.Task; });
        var second = once.Run(() => { starts++; return Task.FromResult(2); });
        Assert.Same(first, second);
        Assert.Equal(1, starts);
        Assert.True(once.IsRunning);
    }

    [Fact]
    public async Task After_a_run_ends_the_next_call_starts_a_new_one()
    {
        var hold = new TaskCompletionSource<int>();
        var once = new OneAtATime<int>();
        var first = once.Run(() => hold.Task);
        hold.SetResult(1);
        Assert.Equal(1, await first);
        Assert.False(once.IsRunning);
        Assert.Equal(2, await once.Run(() => Task.FromResult(2)));
    }

    [Fact]
    public async Task A_run_that_ends_at_once_is_never_handed_out_again()
    {
        var once = new OneAtATime<int>();
        Assert.Equal(1, await once.Run(() => Task.FromResult(1)));
        Assert.False(once.IsRunning);
        Assert.Equal(2, await once.Run(() => Task.FromResult(2)));
    }

    [Fact]
    public void Nothing_runs_before_the_first_call()
    {
        Assert.False(new OneAtATime<int>().IsRunning);
    }
}
