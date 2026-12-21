using System.Text.Json;

namespace Budgeting.Api.About;

/// <summary>
/// A small JSON file the tray writes in the data directory (<c>update.json</c>, <c>update-check.json</c>,
/// <c>update-answer.json</c>; docs/SPEC.md 4.35 and 4.36), read at most <see cref="MaxBytes"/> while the tray may be writing,
/// replacing or deleting it.
/// </summary>
public static class SmallJsonFile
{
    public const int MaxBytes = 1024;

    private static ReadOnlySpan<byte> Bom => [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// The bytes of <paramref name="fileName"/> in <paramref name="dataDir"/>, as they are (a byte order mark kept), or null
    /// when it holds more than <see cref="MaxBytes"/>. Throws as <see cref="FileStream"/> does: a file not there, or held by
    /// another with no sharing.
    /// </summary>
    public static ReadOnlyMemory<byte>? ReadBounded(string dataDir, string fileName)
    {
        using var stream = new FileStream(Path.Combine(dataDir, fileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[MaxBytes + 1];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = stream.Read(buffer, read, buffer.Length - read);
            if (n == 0) break;
            read += n;
        }
        if (read > MaxBytes) return null;
        return buffer.AsMemory(0, read);
    }

    /// <summary>
    /// What <paramref name="read"/> makes of the file's JSON object, past a byte order mark. Anything else (no file, too long,
    /// not JSON, not an object, a value <paramref name="read"/> cannot read) reads as null, and nothing here ever throws.
    /// </summary>
    public static T? Read<T>(string dataDir, string fileName, Func<JsonElement, T?> read) where T : class
    {
        try
        {
            if (ReadBounded(dataDir, fileName) is not { } bytes) return null;
            if (bytes.Span.StartsWith(Bom)) bytes = bytes[3..];
            using var document = JsonDocument.Parse(bytes);
            return document.RootElement.ValueKind == JsonValueKind.Object ? read(document.RootElement) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            // GetString throws InvalidOperationException, not JsonException, on a lone surrogate escape (AGENTS.md).
            return null;
        }
    }
}
