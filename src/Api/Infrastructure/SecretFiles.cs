namespace Budgeting.Api.Infrastructure;

/// <summary>
/// Lets any setting be supplied as a file. If the environment has <c>NAME_FILE=/run/secrets/x</c>,
/// the contents of that file become the value of <c>NAME</c>. This is how container secrets are passed in,
/// so passwords and client secrets never appear in the environment or the compose file.
/// </summary>
public static class SecretFiles
{
    private const string Suffix = "_FILE";

    /// <summary>
    /// Settings that end in _FILE but are not "read this file as the value". The recovery file is read by
    /// sign-in itself, may legitimately be absent, and holds a password that must not be copied into configuration. The
    /// recovery outcome file is where recovery writes, and does not exist until it does (docs/SPEC.md 4.34).
    /// </summary>
    private static readonly HashSet<string> NotSecretFiles = new(StringComparer.OrdinalIgnoreCase) { "AUTH_RESET_ADMIN_PASSWORD_FILE", "AUTH_RESET_OUTCOME_FILE" };

    public static IConfigurationBuilder AddSecretFiles(this IConfigurationBuilder builder) =>
        builder.AddSecretFiles(Environment.GetEnvironmentVariables());

    /// <summary>The same, reading <paramref name="environment"/> instead of the process's environment (for tests).</summary>
    internal static IConfigurationBuilder AddSecretFiles(this IConfigurationBuilder builder, System.Collections.IDictionary environment)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in environment)
        {
            var key = (string)entry.Key;
            var path = entry.Value as string;
            if (!key.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(path) || NotSecretFiles.Contains(key)) continue;
            if (!File.Exists(path)) throw new InvalidOperationException($"{key} points to a file that does not exist.");
            values[key[..^Suffix.Length]] = File.ReadAllText(path).Trim();
        }
        return builder.AddInMemoryCollection(values);
    }
}
