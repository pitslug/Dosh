using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Budgeting.Tray.Rules;

/// <summary>
/// The update the tray has downloaded, told to the server through <c>update.json</c> in the data folder's
/// <c>config</c> (docs/SPEC.md 4.35 and 4.36). Only the tray writes it.
/// </summary>
public static partial class UpdateState
{
    /// <summary>The file's name in the data folder's <c>config</c>.</summary>
    public const string FileName = "update.json";

    // The release and test shapes of docs/SPEC.md 4.16 and 4.35, as ReleaseVersions in src/Api reads them.
    [GeneratedRegex("^(0|[1-9][0-9]*)[.](0|[1-9][0-9]*)[.](0|[1-9][0-9]*)\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseShape();

    [GeneratedRegex("^(0|[1-9][0-9]*)[.](0|[1-9][0-9]*)[.](0|[1-9][0-9]*)-test[.](0|[1-9][0-9]*)\\z", RegexOptions.CultureInvariant)]
    private static partial Regex TestShape();

    /// <summary>
    /// Whether a version is a test build's (<c>X.Y.Z-test.n</c>): such a tray takes test builds as well as releases.
    /// </summary>
    public static bool IsTestBuild(string version) => TestShape().IsMatch(version);

    /// <summary>
    /// Writes <c>{ "version": "X.Y.Z" }</c> whole, for a release or test version only. Throws <see cref="IOException"/>
    /// when the file is held open (the server reading it at that moment); the tray catches it and writes again at its next
    /// check.
    /// </summary>
    public static void WriteReady(string configDir, string version)
    {
        if (!ReleaseShape().IsMatch(version) && !IsTestBuild(version))
            throw new ArgumentException("An update's version is a release or test version.", nameof(version));

        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("version", version);
            json.WriteEndObject();
        }
        AtomicFile.WriteAllText(Path.Combine(configDir, FileName), Encoding.UTF8.GetString(buffer.ToArray()));
    }

    /// <summary>The tray's answer to the web page's update request, read by the server once the answered event is set.</summary>
    public const string AnswerFileName = "update-answer.json";

    /// <summary>The server's request id, written before it signals the update event; the tray echoes it in its answer.</summary>
    public const string RequestFileName = "update-request.txt";

    /// <summary>
    /// The answer "taken": <c>{ "answer": "taken", "version": "X.Y.Z" }</c>, the version this tray installs now. Throws
    /// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it cannot be written; the tray then gives no
    /// answer and acts on nothing.
    /// </summary>
    public static void WriteTaken(string configDir, string version)
    {
        if (!ReleaseShape().IsMatch(version) && !IsTestBuild(version))
            throw new ArgumentException("An update's version is a release or test version.", nameof(version));
        WriteAnswer(configDir, "taken", version);
    }

    /// <summary>The answer "checking": <c>{ "answer": "checking" }</c>; the tray acts on nothing.</summary>
    public static void WriteChecking(string configDir) => WriteAnswer(configDir, "checking", null);

    private static void WriteAnswer(string configDir, string answer, string? version)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("answer", answer);
            if (version is not null) json.WriteString("version", version);
            json.WriteEndObject();
        }
        AtomicFile.WriteAllText(Path.Combine(configDir, AnswerFileName), Encoding.UTF8.GetString(buffer.ToArray()));
    }

    /// <summary>
    /// Deletes the file: no update is ready. Throws <see cref="IOException"/> when the file is held open; the tray catches
    /// it and clears again at its next check.
    /// </summary>
    public static void Clear(string configDir) => File.Delete(Path.Combine(configDir, FileName));
}
