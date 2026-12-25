namespace Budgeting.Tray.Rules.Tests;

/// <summary>The tray's command line (docs/SPEC.md 4.34 and 4.35), and what a second start does with it.</summary>
public class TrayArgumentsTests
{
    [Fact]
    public void No_arguments_is_an_ordinary_start_that_opens_the_pages()
    {
        var args = TrayArguments.Parse([], out var refusal)!;

        Assert.Null(refusal);
        Assert.False(args.StartedAtSignIn);
        Assert.False(args.NoBrowser);
        Assert.True(args.OpensBrowser);
    }

    [Fact]
    public void A_start_at_sign_in_opens_nothing()
    {
        var args = TrayArguments.Parse([TrayArguments.AtSignIn], out _)!;

        Assert.True(args.StartedAtSignIn);
        Assert.False(args.OpensBrowser);
    }

    [Fact]
    public void A_start_from_an_earlier_version_whose_page_loads_itself_again_opens_nothing()
    {
        var args = TrayArguments.Parse([TrayArguments.WithoutBrowser], out _)!;

        Assert.True(args.NoBrowser);
        Assert.False(args.StartedAtSignIn);
        Assert.False(args.OpensBrowser);
    }

    [Fact]
    public void Arguments_it_does_not_know_are_left_alone()
    {
        var args = TrayArguments.Parse(["--veloapp-something", TrayArguments.WithoutBrowser], out var refusal)!;

        Assert.Null(refusal);
        Assert.True(args.NoBrowser);
    }

    [Fact]
    public void A_hand_run_needs_its_own_data_folder()
    {
        Assert.Null(TrayArguments.Parse([TrayArguments.Server, "server.exe"], out var refusal));
        Assert.NotNull(refusal);
        Assert.Null(TrayArguments.Parse([TrayArguments.Data], out refusal));
        Assert.NotNull(refusal);

        var args = TrayArguments.Parse([TrayArguments.Server, "server.exe", TrayArguments.Data, "data"], out refusal)!;
        Assert.Null(refusal);
        Assert.True(Path.IsPathFullyQualified(args.ServerExe!));
        Assert.True(Path.IsPathFullyQualified(args.DataFolder!));
    }
}
