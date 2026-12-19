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

    /// <summary>The last check's moment and outcome, read by the server for the version read's <c>lastCheck</c> (docs/SPEC.md 4.36).</summary>
    public const string CheckFileName = "update-check.json";

    /// <summary>A check found a newer version and is downloading it (written before the download, and again when a check joins it).</summary>
    public const string Downloading = "downloading";

    /// <summary>A check found a newer version but its download failed (or ran out of time).</summary>
    public const string DownloadFailed = "downloadFailed";

    /// <summary>The words a check record may hold: the three ends of a check and the two of its download.</summary>
    public static readonly IReadOnlyList<string> CheckRecords = ["upToDate", "found", "failed", Downloading, DownloadFailed];

    /// <summary>
    /// Writes the end of a check, <c>{ "at": moment, "outcome": "upToDate" | "found" | "failed" }</c>, whole: found for an
    /// update ready (announced now or before). The download's two records go through the word overload. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>
    /// when it cannot be written; the check is unaffected.
    /// </summary>
    public static void WriteCheck(string configDir, DateTimeOffset at, UpdateCheckOutcome outcome) => WriteCheck(configDir, at, outcome switch
    {
        UpdateCheckOutcome.UpToDate => "upToDate",
        UpdateCheckOutcome.NewlyReady or UpdateCheckOutcome.StillReady => "found",
        UpdateCheckOutcome.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    });

    /// <summary>
    /// Writes <c>{ "at": moment, "outcome": word }</c> whole for one of <see cref="CheckRecords"/>, any other word refused
    /// (<see cref="ArgumentException"/>). The page waits on it (docs/SPEC.md 4.36): a record is written at each phase the page
    /// has words for. Throws as the other writes do when it cannot be written.
    /// </summary>
    public static void WriteCheck(string configDir, DateTimeOffset at, string word)
    {
        if (!CheckRecords.Contains(word, StringComparer.Ordinal)) throw new ArgumentException("Not a check record's word.", nameof(word));
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("at", at);
            json.WriteString("outcome", word);
            json.WriteEndObject();
        }
        AtomicFile.WriteAllText(Path.Combine(configDir, CheckFileName), Encoding.UTF8.GetString(buffer.ToArray()));
    }

    /// <summary>The tray's answer to the web page's update request, read by the server once the answered event is set.</summary>
    public const string AnswerFileName = "update-answer.json";

    /// <summary>The server's request id, written before it signals the update event; the tray echoes it in its answer.</summary>
    public const string RequestFileName = "update-request.txt";

    /// <summary>
    /// The answer "taken": <c>{ "answer": "taken", "version": "X.Y.Z", "request": id }</c>, the version this tray installs
    /// now and the server's request id echoed. Throws
    /// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it cannot be written; the tray then gives no
    /// answer and acts on nothing.
    /// </summary>
    public static void WriteTaken(string configDir, string version, string request)
    {
        if (!ReleaseShape().IsMatch(version) && !IsTestBuild(version))
            throw new ArgumentException("An update's version is a release or test version.", nameof(version));
        WriteAnswer(configDir, "taken", version, request);
    }

    /// <summary>The answer "checking": <c>{ "answer": "checking", "request": id }</c>; the tray acts on nothing.</summary>
    public static void WriteChecking(string configDir, string request) => WriteAnswer(configDir, "checking", null, request);

    /// <summary>Removes the answer (a request that turned late while it was written). Throws as <see cref="File.Delete"/>.</summary>
    public static void ClearAnswer(string configDir) => File.Delete(Path.Combine(configDir, AnswerFileName));

    private static void WriteAnswer(string configDir, string answer, string? version, string request)
    {
        if (!RequestShape().IsMatch(request)) throw new ArgumentException("A request id is 32 lowercase hex characters.", nameof(request));
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("answer", answer);
            if (version is not null) json.WriteString("version", version);
            json.WriteString("request", request);
            json.WriteEndObject();
        }
        AtomicFile.WriteAllText(Path.Combine(configDir, AnswerFileName), Encoding.UTF8.GetString(buffer.ToArray()));
    }

    [GeneratedRegex("^[0-9a-f]{32}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex RequestShape();

    /// <summary>
    /// The server's request id from <see cref="RequestFileName"/>: exactly 32 lowercase hex characters (a line ending
    /// after them allowed), read at most 64 bytes; null for anything else, a missing file or one that cannot be read.
    /// </summary>
    public static string? ReadRequest(string configDir)
    {
        try
        {
            using var stream = new FileStream(Path.Combine(configDir, RequestFileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[65];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = stream.Read(buffer, read, buffer.Length - read);
                if (n == 0) break;
                read += n;
            }
            if (read > 64) return null;
            var text = Encoding.ASCII.GetString(buffer, 0, read).TrimEnd('\r', '\n');
            return RequestShape().IsMatch(text) ? text : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Deletes the file: no update is ready. Throws <see cref="IOException"/> when the file is held open; the tray catches
    /// it and clears again at its next check.
    /// </summary>
    public static void Clear(string configDir) => File.Delete(Path.Combine(configDir, FileName));
}
