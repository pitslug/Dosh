using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Budgeting.Tray.Rules;

/// <summary>
/// What the tray keeps in <c>desktop.json</c> in the data folder (docs/SPEC.md 4.34): the port, the backup folder, this
/// install's id, the last backup's time, outcome and folder, and whether the first start has happened. A field that is missing
/// or fails its check is null (or false).
/// </summary>
public sealed record DesktopSettings(
    int? Port,
    string? BackupFolder,
    string? InstallId,
    DateTimeOffset? LastBackupAt,
    bool LastBackupFailed,
    bool FirstStartDone)
{
    /// <summary>
    /// The folder the last successful copy went to (docs/SPEC.md 4.34). A folder set that differs from it has had no copy
    /// yet, so the next start asks for one. Missing in a file written before it was kept: read as the folder set.
    /// </summary>
    public string? LastBackupFolder { get; init; }

    /// <summary>Every field missing: a first start.</summary>
    public static DesktopSettings Empty { get; } = new(null, null, null, null, false, false);
}

/// <summary>Reads and writes <see cref="DesktopSettings"/>.</summary>
public static partial class DesktopSettingsFile
{
    /// <summary>The file's name in the data folder.</summary>
    public const string FileName = "desktop.json";

    /// <summary>The lowest port the file keeps; below it Windows reserves the ports.</summary>
    public const int LowestPort = 1024;

    /// <summary>The highest port there is.</summary>
    public const int HighestPort = 65535;

    // The settings are a few hundred bytes; anything far larger is not this file.
    private const int MaxBytes = 64 * 1024;

    [GeneratedRegex("^[0-9a-f]{8}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex InstallIdShape();

    /// <summary>Whether a value has the shape of an install id: exactly eight lowercase hex characters.</summary>
    public static bool IsInstallId(string? value) => value is not null && InstallIdShape().IsMatch(value);

    /// <summary>
    /// Reads the file. A file that is not there, too large or does not parse as a JSON object reads as every field
    /// missing; a field that fails its check reads as that field missing.
    /// </summary>
    public static DesktopSettings Read(string path)
    {
        byte[] bytes;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxBytes) return DesktopSettings.Empty;
            bytes = File.ReadAllBytes(path);
        }
        catch (FileNotFoundException) { return DesktopSettings.Empty; }
        catch (DirectoryNotFoundException) { return DesktopSettings.Empty; }

        // A file saved by an editor may start with a byte order mark, which the JSON reader refuses.
        ReadOnlyMemory<byte> text = bytes;
        if (bytes is [0xEF, 0xBB, 0xBF, ..]) text = text[3..];

        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch (JsonException) { return DesktopSettings.Empty; }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return DesktopSettings.Empty;

            var port = Field(root, "port", e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var p)
                && p is >= LowestPort and <= HighestPort ? p : (int?)null);
            var backupFolder = Field(root, "backupFolder", e => e.ValueKind == JsonValueKind.String
                && e.GetString() is { } s && Path.IsPathFullyQualified(s) ? s : null);
            var installId = Field(root, "installId", e => e.ValueKind == JsonValueKind.String
                && e.GetString() is { } s && IsInstallId(s) ? s : null);
            var lastBackupAt = Field(root, "lastBackupAt", e => e.ValueKind == JsonValueKind.String
                && e.TryGetDateTimeOffset(out var t) ? t : (DateTimeOffset?)null);
            var lastBackupFailed = Field(root, "lastBackupFailed", e => e.ValueKind == JsonValueKind.True ? true : (bool?)null);
            var firstStartDone = Field(root, "firstStartDone", e => e.ValueKind == JsonValueKind.True ? true : (bool?)null);
            var lastBackupFolder = Field(root, "lastBackupFolder", e => e.ValueKind == JsonValueKind.String
                && e.GetString() is { } s && Path.IsPathFullyQualified(s) ? s : null);

            return new DesktopSettings(port, backupFolder, installId, lastBackupAt, lastBackupFailed ?? false,
                firstStartDone ?? false) { LastBackupFolder = lastBackupFolder };
        }
    }

    // A reader that cannot throw: GetString throws InvalidOperationException, not JsonException, on a lone surrogate
    // escape (AGENTS.md, outside JSON).
    private static T? Field<T>(JsonElement root, string name, Func<JsonElement, T?> read)
    {
        if (!root.TryGetProperty(name, out var element)) return default;
        try { return read(element); }
        catch (InvalidOperationException) { return default; }
        catch (FormatException) { return default; }
    }

    /// <summary>Writes the file whole: a temporary file beside it, then moved over it.</summary>
    public static void Write(string path, DesktopSettings value)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            if (value.Port is { } port) json.WriteNumber("port", port);
            if (value.BackupFolder is { } folder) json.WriteString("backupFolder", folder);
            if (value.InstallId is { } id) json.WriteString("installId", id);
            if (value.LastBackupAt is { } at) json.WriteString("lastBackupAt", at);
            json.WriteBoolean("lastBackupFailed", value.LastBackupFailed);
            json.WriteBoolean("firstStartDone", value.FirstStartDone);
            if (value.LastBackupFolder is { } lastFolder) json.WriteString("lastBackupFolder", lastFolder);
            json.WriteEndObject();
        }
        AtomicFile.WriteAllText(path, Encoding.UTF8.GetString(buffer.ToArray()));
    }

    /// <summary>
    /// Reads the file, applies <paramref name="change"/> and writes the result. The tray changes the file only through this,
    /// and only on its one thread (the start before the tray's loop runs on that thread too), so no two changes interleave.
    /// Returns what was written.
    /// </summary>
    public static DesktopSettings Update(string path, Func<DesktopSettings, DesktopSettings> change)
    {
        var next = change(Read(path));
        Write(path, next);
        return next;
    }

    /// <summary>A new install id: eight random lowercase hex characters, made at the first start.</summary>
    public static string NewInstallId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
}
