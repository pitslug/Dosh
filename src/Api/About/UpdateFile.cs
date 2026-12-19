using System.Text.Json;

namespace Budgeting.Api.About;

/// <summary>
/// What the Windows app's tray has downloaded (docs/SPEC.md 4.35 and 4.36): <c>update.json</c> in the data directory,
/// written only by the tray. Read on each version read on Windows: at most <see cref="MaxBytes"/>, a JSON object whose
/// <c>version</c> is a release or test version. Anything else (no file, too long, not JSON, another shape) reads as no
/// update, and nothing here ever throws.
/// </summary>
public static class UpdateFile
{
    public const string FileName = "update.json";
    public const int MaxBytes = 1024;

    private static ReadOnlySpan<byte> Bom => [0xEF, 0xBB, 0xBF];

    public static string? Read(string dataDir)
    {
        try
        {
            using var stream = new FileStream(Path.Combine(dataDir, FileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[MaxBytes + 1];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = stream.Read(buffer, read, buffer.Length - read);
                if (n == 0) break;
                read += n;
            }
            if (read > MaxBytes) return null;

            var body = buffer.AsMemory(0, read);
            if (body.Span.StartsWith(Bom)) body = body[3..];
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!document.RootElement.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.String) return null;
            var text = version.GetString();
            return text is not null && (ReleaseVersions.IsRelease(text) || ReleaseVersions.IsTest(text)) ? text : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            // GetString throws InvalidOperationException, not JsonException, on a lone surrogate escape (AGENTS.md).
            return null;
        }
    }
}
