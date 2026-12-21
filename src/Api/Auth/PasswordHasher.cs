using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace Budgeting.Api.Auth;

/// <summary>
/// Argon2id password hashing. The stored string is in the standard PHC format,
/// <c>$argon2id$v=19$m=19456,t=2,p=1$&lt;salt&gt;$&lt;hash&gt;</c>, so the parameters travel with each hash:
/// they can be raised later and old hashes still verify (and are re-hashed at the next successful sign-in).
/// </summary>
public sealed class PasswordHasher
{
    /// <summary>
    /// Current parameters: 19 MiB of memory, 2 passes, 1 lane. This is the OWASP Password Storage Cheat Sheet's
    /// recommended Argon2id configuration, chosen to stay quick enough on a small home server.
    /// </summary>
    public static readonly Argon2Parameters Current = new(MemoryKiB: 19456, Iterations: 2, Parallelism: 1);

    private const int Argon2Version = 19; // 0x13, the only version Konscious implements
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    private readonly Argon2Parameters _parameters;
    private readonly Lazy<string> _dummyHash;

    public PasswordHasher() : this(Current) { }

    public PasswordHasher(Argon2Parameters parameters)
    {
        _parameters = parameters;
        // Verified against when the username does not exist, so a miss costs the same time as a wrong password.
        _dummyHash = new Lazy<string>(() => Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))));
    }

    public string DummyHash => _dummyHash.Value;

    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Compute(password, salt, _parameters, HashBytes);
        return string.Create(CultureInfo.InvariantCulture,
            $"$argon2id$v={Argon2Version}$m={_parameters.MemoryKiB},t={_parameters.Iterations},p={_parameters.Parallelism}${Encode(salt)}${Encode(hash)}");
    }

    /// <summary>
    /// Checks a password in constant time. A malformed stored hash never verifies, and nor does an empty password (no account
    /// has one, and the hash refuses empty input): a sign-in with none is the ordinary wrong-password answer.
    /// </summary>
    public bool Verify(string password, string storedHash)
    {
        if (password.Length == 0) return false;
        if (!TryParse(storedHash, out var parameters, out var salt, out var expected)) return false;
        var actual = Compute(password, salt, parameters, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>True when the stored hash was made with different parameters from the current ones.</summary>
    public bool NeedsRehash(string storedHash) =>
        !TryParse(storedHash, out var parameters, out _, out _) || parameters != _parameters;

    private static byte[] Compute(string password, byte[] salt, Argon2Parameters parameters, int length)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            MemorySize = parameters.MemoryKiB,
            Iterations = parameters.Iterations,
            DegreeOfParallelism = parameters.Parallelism,
        };
        return argon.GetBytes(length);
    }

    private static bool TryParse(string stored, out Argon2Parameters parameters, out byte[] salt, out byte[] hash)
    {
        parameters = default;
        salt = hash = [];
        // "", "argon2id", "v=19", "m=..,t=..,p=..", salt, hash
        var parts = stored.Split('$');
        if (parts.Length != 6 || parts[0].Length != 0 || parts[1] != "argon2id") return false;
        if (parts[2] != $"v={Argon2Version}") return false;

        int? m = null, t = null, p = null;
        foreach (var pair in parts[3].Split(','))
        {
            var kv = pair.Split('=');
            if (kv.Length != 2 || !int.TryParse(kv[1], NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0) return false;
            switch (kv[0])
            {
                case "m": m = value; break;
                case "t": t = value; break;
                case "p": p = value; break;
                default: return false;
            }
        }
        if (m is null || t is null || p is null) return false;

        try
        {
            salt = Decode(parts[4]);
            hash = Decode(parts[5]);
        }
        catch (FormatException)
        {
            return false;
        }
        if (salt.Length < 8 || hash.Length < 16) return false;

        parameters = new Argon2Parameters(m.Value, t.Value, p.Value);
        return true;
    }

    // PHC strings use standard base64 without padding.
    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=');

    private static byte[] Decode(string text) => Convert.FromBase64String(text.PadRight(text.Length + (4 - text.Length % 4) % 4, '='));
}

public readonly record struct Argon2Parameters(int MemoryKiB, int Iterations, int Parallelism);
