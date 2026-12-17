using System.Text.Json;

namespace Budgeting.Tray.Rules;

/// <summary>
/// The name the tray shows (docs/SPEC.md 4.34): <c>APP_NAME</c> as the server's publish sets it, read from its
/// <c>appsettings.json</c> and then <c>appsettings.Production.json</c> (the later wins), as the server reads them; the tray
/// gives the server no <c>APP_NAME</c> of its own. Otherwise the server's default.
/// </summary>
public static class AppName
{
    /// <summary>The server's own default (<c>AuthSettings.DefaultAppName</c>; AppNameTests compares them).</summary>
    public const string Default = "Dosh";

    /// <summary>The tooltip holds at most 127 characters; the longest sentence it shows adds about 40 to the name.</summary>
    public const int MaxLength = 60;

    private static readonly string[] Files = ["appsettings.json", "appsettings.Production.json"];

    /// <summary>The display name for the server published in <paramref name="serverFolder"/>. Never throws.</summary>
    public static string FromServerFolder(string serverFolder)
    {
        var name = Default;
        foreach (var file in Files)
            if (Read(Path.Combine(serverFolder, file)) is { } found) name = found;
        return name.Length > MaxLength ? name[..MaxLength] : name;
    }

    private static string? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            // A stream, so a byte order mark an editor wrote is skipped.
            using var stream = File.OpenRead(path);
            using var doc = JsonDocument.Parse(stream,
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            string? found = null;
            // Configuration keys are matched with case ignored.
            foreach (var property in doc.RootElement.EnumerateObject())
                if (string.Equals(property.Name, "APP_NAME", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.String
                    && property.Value.GetString()?.Trim() is { Length: > 0 } value)
                    found = value;
            return found;
        }
        // GetString throws InvalidOperationException on a lone surrogate escape (AGENTS.md, outside JSON).
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>How long a stop waits for the server to finish after its input is closed, before it is ended (docs/SPEC.md 4.34).</summary>
public static class ServerStops
{
    /// <summary>Quit, Restart to update, and the stops of a reset.</summary>
    public static readonly TimeSpan QuitWait = TimeSpan.FromSeconds(15);

    /// <summary>Windows signing out or shutting down: within the about five seconds Windows allows a program without a window.</summary>
    public static readonly TimeSpan SessionEndWait = TimeSpan.FromSeconds(4);
}
