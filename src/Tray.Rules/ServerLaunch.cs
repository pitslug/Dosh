using System.Diagnostics;

namespace Budgeting.Tray.Rules;

/// <summary>
/// How the server is started (docs/SPEC.md 4.34): the tray and the smoke test start it only through this, so it always
/// runs with exactly the environment given and its standard input held by the starter.
/// </summary>
public static class ServerLaunch
{
    /// <summary>
    /// The start for the server's executable: no shell, no window, its three standard streams redirected (closing its
    /// input stops it), run from its own folder (where its web client is), and an environment holding only
    /// <paramref name="environment"/>.
    /// </summary>
    public static ProcessStartInfo StartInfo(string serverExe, IReadOnlyDictionary<string, string> environment)
    {
        if (!Path.IsPathFullyQualified(serverExe))
            throw new ArgumentException("The server's executable must be a full path.", nameof(serverExe));

        var info = new ProcessStartInfo(serverExe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(serverExe)!,
        };
        // The start copies the tray's own environment unless it is cleared: nothing the person set may reach the server.
        info.Environment.Clear();
        foreach (var (name, value) in environment) info.Environment[name] = value;
        return info;
    }
}
