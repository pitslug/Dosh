namespace Budgeting.Tray.Rules;

/// <summary>
/// The tray's command line (docs/SPEC.md 4.34 and 4.35): <c>--at-sign-in</c> (the Run entry's start), <c>--no-browser</c>
/// (<see cref="WithoutBrowser"/>), and for a hand run <c>--server &lt;exe&gt; --data &lt;folder&gt;</c>.
/// </summary>
public sealed record TrayArguments(bool StartedAtSignIn, string? ServerExe, string? DataFolder, bool NoBrowser = false)
{
    public const string AtSignIn = "--at-sign-in";

    /// <summary>
    /// Only from a tray of 1.6.0 or before that installed this version because the web page asked: that page loads itself
    /// again, so this start opens no tab (docs/SPEC.md 4.35). No tray gives it now.
    /// </summary>
    public const string WithoutBrowser = "--no-browser";

    public const string Server = "--server";
    public const string Data = "--data";

    /// <summary>
    /// Whether this start opens the pages: once the server answers, and on a second start while a tray runs. Neither a start
    /// at sign-in nor one with <see cref="WithoutBrowser"/> opens them.
    /// </summary>
    public bool OpensBrowser => !StartedAtSignIn && !NoBrowser;

    /// <summary>
    /// Reads the arguments. <c>--server</c> needs <c>--data</c>, so a hand run never touches the real data folder.
    /// Arguments it does not know are left alone (an installer may add its own).
    /// </summary>
    public static TrayArguments? Parse(IReadOnlyList<string> args, out string? refusal)
    {
        var atSignIn = false;
        var noBrowser = false;
        string? server = null, data = null;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case AtSignIn:
                    atSignIn = true;
                    break;
                case WithoutBrowser:
                    noBrowser = true;
                    break;
                case Server or Data when i + 1 >= args.Count || args[i + 1].Length == 0:
                    refusal = args[i] + " needs a path after it.";
                    return null;
                case Server:
                    server = FullPath(args[++i]);
                    break;
                case Data:
                    data = FullPath(args[++i]);
                    break;
            }
        }
        if (server is not null && data is null)
        {
            refusal = Server + " needs " + Data + " <folder> too, so a hand run never uses the real data folder.";
            return null;
        }
        refusal = null;
        return new TrayArguments(atSignIn, server, data, noBrowser);
    }

    private static string FullPath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
