namespace Budgeting.Api.Infrastructure;

/// <summary>
/// Lets any of the app's own settings be supplied as a file. If the environment has <c>NAME_FILE=/run/secrets/x</c> and
/// <c>NAME</c> is one of <see cref="Settings"/>, the contents of that file become the value of <c>NAME</c>. This is how container
/// secrets are passed in, so passwords and client secrets never appear in the environment or the compose file. Any other
/// <c>*_FILE</c> variable (<c>SSL_CERT_FILE</c>, say, which belongs to another program) is left alone.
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

    /// <summary>The settings the app reads (docs/SPEC.md 6, 6.1, 4.18, 4.34, 4.36): only these may be given as a file.</summary>
    public static readonly IReadOnlySet<string> Settings = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "APP_NAME", "DB_HOST", "DB_PORT", "DB_NAME", "DB_USER", "DB_PASSWORD", "DB_PROVIDER", "DB_SQLITE", "DB_SNAPSHOT",
        "AUTH_PASSWORD_ENABLED", "OIDC_ISSUER", "OIDC_CLIENT_ID", "OIDC_CLIENT_SECRET", "OIDC_SCOPES", "OIDC_LABEL", "OIDC_AUTO_CREATE",
        "TRUSTED_PROXIES", "DATA_DIR", "LOG_LEVEL", "LOG_FORMAT", "BANK_FEED_ISSUER", "BANK_FEED_API", "BANK_FEED_CONSENT",
        "UPDATE_CHECK", "UPDATE_REPOSITORY", "UPDATE_CHECK_EVENT", "UPDATE_INSTALL_EVENT", "INSTALL_KIND", "STOP_WHEN_STDIN_CLOSES",
    };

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
            if (!Settings.Contains(key[..^Suffix.Length])) continue;
            if (!File.Exists(path)) throw new InvalidOperationException($"{key} points to a file that does not exist.");
            values[key[..^Suffix.Length]] = File.ReadAllText(path).Trim();
        }
        return builder.AddInMemoryCollection(values);
    }
}
