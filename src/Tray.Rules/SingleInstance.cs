using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Budgeting.Tray.Rules;

/// <summary>
/// One tray per data folder, and so per Windows account (docs/SPEC.md 4.34 "Starting and stopping"): a lock file in the data
/// folder, held open with no sharing for the tray's life. The data folder is under the account's own <c>%LOCALAPPDATA%</c>
/// and inherits its access list, so no other Windows account can create or hold the file first, as it could a kernel
/// object's name; and Windows lets go of it when the process ends, however it ends.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    /// <summary>The lock file's name in the data folder.</summary>
    public const string FileName = "tray.lock";

    private readonly FileStream held;

    private SingleInstance(FileStream held) => this.held = held;

    /// <summary>
    /// Takes the lock, making the data folder first when it is not there; null when another tray of this account holds it
    /// (<see cref="HeldElsewhere"/>). Throws for anything else: a folder or file that cannot be made or opened, or a path
    /// that is not a full one.
    /// </summary>
    public static SingleInstance? TryTake(string dataFolder)
    {
        if (!Path.IsPathFullyQualified(dataFolder))
            throw new ArgumentException("The data folder must be a full path.", nameof(dataFolder));
        Directory.CreateDirectory(dataFolder);
        try
        {
            return new SingleInstance(new FileStream(Path.Combine(dataFolder, FileName), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None, bufferSize: 1, FileOptions.None));
        }
        catch (IOException e) when (HeldElsewhere(e))
        {
            // Open in another process with no sharing: a tray of this account is running.
            return null;
        }
    }

    /// <summary>
    /// Whether opening a lock file failed because another process holds it: the system's sharing violation only (Windows
    /// <c>ERROR_SHARING_VIOLATION</c>; elsewhere the errno .NET reports for a held <c>flock</c>, EWOULDBLOCK). Anything else
    /// is a failure of its own and is thrown on.
    /// </summary>
    public static bool HeldElsewhere(IOException e) => OperatingSystem.IsWindows()
        ? e.HResult == unchecked((int)0x80070020)
        : e.HResult == (OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD() ? 35 : 11);

    public void Dispose() => held.Dispose();
}

/// <summary>
/// Whether a named kernel object (an event the tray waits on or sets) may be trusted (docs/SPEC.md 4.34): only one this
/// process created, or one already there whose owner is this Windows account. Another account can make an object under any
/// name in <c>Global\</c>, with an access list of its own, but cannot make this account its owner.
/// </summary>
public static class KernelObjectTrust
{
    public static bool Trusts(bool createdNew, string? ownerSid, string accountSid) =>
        createdNew || (ownerSid is { Length: > 0 } && string.Equals(ownerSid, accountSid, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// How the tray knows the server it started is the one answering (docs/SPEC.md 4.34): each start gives the server a new
/// proof in its environment (<see cref="ServerEnvironment.HealthProofVariable"/>), the server echoes it on
/// <c>/api/health</c> in <see cref="ProofHeader"/>, and an answer counts only when it carries exactly that proof. Another
/// program holding the port while the server migrates (another Windows account's included) cannot know it.
/// </summary>
public static partial class ServerHealth
{
    /// <summary>The header the server's <c>/api/health</c> echoes the proof in.</summary>
    public const string ProofHeader = "X-Health-Proof";

    [GeneratedRegex("^[0-9a-f]{32}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProofShape();

    /// <summary>A new proof: 32 random lowercase hex characters.</summary>
    public static string NewProof() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>Whether a value has a proof's shape.</summary>
    public static bool IsProof(string? value) => value is not null && ProofShape().IsMatch(value);

    /// <summary>Whether an answer is this start's server: a 200 carrying <paramref name="proof"/>, once and exactly.</summary>
    public static bool IsOurs(int status, IEnumerable<string>? proofHeaderValues, string proof)
    {
        if (status != 200 || proofHeaderValues is null) return false;
        var values = proofHeaderValues.ToList();
        return values.Count == 1 && IsProof(proof) && CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(values[0]), System.Text.Encoding.ASCII.GetBytes(proof));
    }
}
