namespace Budgeting.Tray.Rules;

/// <summary>
/// What the tray deletes at its own start (docs/SPEC.md 4.34 "Reset password"): a reset's two files, so a crash mid-reset
/// never leaves a password on disk past the next start.
/// </summary>
public static class Leftovers
{
    /// <summary>The reset files present in <paramref name="configDir"/>; nothing else.</summary>
    public static IReadOnlyList<string> ToDelete(string configDir) =>
        new[] { ResetRequest.RequestFileName, ResetRequest.OutcomeFileName }
            .Select(name => Path.Combine(configDir, name))
            .Where(File.Exists)
            .ToList();
}
