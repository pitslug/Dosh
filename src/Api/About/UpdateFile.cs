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
    public const int MaxBytes = SmallJsonFile.MaxBytes;

    public static string? Read(string dataDir) => SmallJsonFile.Read(dataDir, FileName, root =>
    {
        if (!root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.String) return null;
        var text = version.GetString();
        return text is not null && (ReleaseVersions.IsRelease(text) || ReleaseVersions.IsTest(text)) ? text : null;
    });
}
