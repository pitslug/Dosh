namespace Budgeting.Api.Infrastructure;

/// <summary>
/// Lets any setting be supplied as a file. If the environment has <c>NAME_FILE=/run/secrets/x</c>,
/// the contents of that file become the value of <c>NAME</c>. This is how container secrets are passed in,
/// so passwords and client secrets never appear in the environment or the compose file.
/// </summary>
public static class SecretFiles
{
    private const string Suffix = "_FILE";

    public static IConfigurationBuilder AddSecretFiles(this IConfigurationBuilder builder)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            var key = (string)entry.Key;
            var path = entry.Value as string;
            if (!key.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(path)) continue;
            if (!File.Exists(path)) throw new InvalidOperationException($"{key} points to a file that does not exist.");
            values[key[..^Suffix.Length]] = File.ReadAllText(path).Trim();
        }
        return builder.AddInMemoryCollection(values);
    }
}
