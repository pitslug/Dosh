using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Budgeting.Api.Auth;

/// <summary>
/// The names an installed phone app knows (docs/SPEC.md 4.41). They can never change once an app has been released: phones
/// already carrying it listen at this address and at no other, so a change would leave them unable to sign in.
/// </summary>
public static class AppAddress
{
    /// <summary>The app's id, which is also the scheme of its address.</summary>
    public const string Id = "io.github.pitslug.dosh";

    /// <summary>Where every single-sign-on trip started by the app ends. No part of it ever comes from a request.</summary>
    public const string SignedIn = Id + "://signed-in";
}

/// <summary>What a code stands for: the challenge it was asked for with, and the session already started for the person.</summary>
public sealed record AppSignIn(string Challenge, Guid UserId, Guid SessionId, string Stamp);

/// <summary>
/// The codes that hand a single sign-on from a phone's browser to the app (docs/SPEC.md 4.41). In memory only, kept as their
/// SHA-256, each for <see cref="Lifetime"/> and one use, and at most <see cref="MaxCodes"/> of them. A restart forgets them all.
/// </summary>
public sealed class AppSignInCodes(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    /// <summary>The most held at once; a new one past it drops the oldest.</summary>
    public const int MaxCodes = 100;

    /// <summary>The length of 32 bytes as base64url with no padding: every code, secret and challenge.</summary>
    private const int TextLength = 43;

    private sealed record Held(byte[] Hash, DateTimeOffset MadeAt, AppSignIn SignIn);

    private readonly object _lock = new();
    private readonly List<Held> _held = []; // oldest first

    /// <summary>How many codes are held, for tests.</summary>
    internal int Count { get { lock (_lock) return _held.Count; } }

    /// <summary>True for 43 characters of base64url, the only shape a challenge may have.</summary>
    public static bool IsChallenge(string? text) =>
        text?.Length == TextLength && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>True when <paramref name="verifier"/> is the secret, as base64url, whose SHA-256 is <paramref name="challenge"/>.</summary>
    public static bool Matches(string? verifier, string challenge)
    {
        if (verifier?.Length != TextLength) return false;
        Span<byte> secret = stackalloc byte[33];
        if (Base64Url.DecodeFromChars(verifier, secret, out _, out var written) != OperationStatus.Done || written != 32) return false;
        var expected = Base64Url.EncodeToString(SHA256.HashData(secret[..written]));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(challenge));
    }

    /// <summary>Makes a code for a sign-in that has passed every check.</summary>
    public string Make(AppSignIn signIn)
    {
        var code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var now = time.GetUtcNow();
        lock (_lock)
        {
            RemoveExpired(now);
            if (_held.Count >= MaxCodes) _held.RemoveAt(0);
            _held.Add(new Held(HashOf(code), now, signIn));
        }
        return code;
    }

    /// <summary>
    /// Takes the code out, so nobody can use it again whatever happens next, and returns what it stands for; null when it is
    /// unknown, used or expired. Finding and removing are one step: of two swaps at once, one gets it.
    /// </summary>
    public AppSignIn? Take(string? code)
    {
        var hash = code?.Length == TextLength ? HashOf(code) : null; // any other length is no code, and is never hashed
        var now = time.GetUtcNow();
        lock (_lock)
        {
            RemoveExpired(now);
            var at = hash is null ? -1 : _held.FindIndex(h => CryptographicOperations.FixedTimeEquals(h.Hash, hash));
            if (at < 0) return null;
            var found = _held[at];
            _held.RemoveAt(at);
            return found.SignIn;
        }
    }

    /// <summary>Either way from now, so a clock set back does not keep a code alive.</summary>
    private void RemoveExpired(DateTimeOffset now) => _held.RemoveAll(h => (now - h.MadeAt).Duration() >= Lifetime);

    private static byte[] HashOf(string code) => SHA256.HashData(Encoding.UTF8.GetBytes(code));
}
