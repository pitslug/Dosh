using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Budgeting.Api.Auth;

/// <summary>
/// The codes of an authenticator app (docs/SPEC.md 4.45): RFC 6238 with SHA-1, 30-second steps and six digits, a pure
/// function of the secret and a time.
/// </summary>
public static class Totp
{
    public const int SecretBytes = 20;
    public const int Digits = 6;
    public const int StepSeconds = 30;

    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(SecretBytes);

    /// <summary>The 30-second step a moment falls in, counted from 1970.</summary>
    public static long StepAt(DateTimeOffset now) => now.ToUnixTimeSeconds() / StepSeconds;

    /// <summary>The code of one step, leading zeros kept.</summary>
    public static string CodeAt(ReadOnlySpan<byte> secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> hash = stackalloc byte[HMACSHA1.HashSizeInBytes];
        HMACSHA1.HashData(secret, counter, hash);
        var truncated = BinaryPrimitives.ReadInt32BigEndian(hash[(hash[^1] & 0x0f)..]) & 0x7fffffff;
        return (truncated % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The step <paramref name="code"/> is right for (now's, or the one either side), or null when it is wrong or its step is
    /// not later than <paramref name="lastStep"/>. Every step is compared, in constant time. When two steps share a code it is
    /// the later one's, or the same code would pass again.
    /// </summary>
    public static long? Accept(ReadOnlySpan<byte> secret, string code, DateTimeOffset now, long lastStep)
    {
        var sent = Encoding.UTF8.GetBytes(code);
        var current = StepAt(now);
        long? accepted = null;
        for (var step = current - 1; step <= current + 1; step++)
        {
            var right = CryptographicOperations.FixedTimeEquals(sent, Encoding.UTF8.GetBytes(CodeAt(secret, step)));
            if (right & step > lastStep) accepted = step;
        }
        return accepted;
    }

    /// <summary>RFC 4648 base 32 without padding, as authenticator apps read a secret.</summary>
    public static string Base32(ReadOnlySpan<byte> bytes)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var text = new StringBuilder();
        int bits = 0, held = 0;
        foreach (var b in bytes)
        {
            held = (held << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                text.Append(alphabet[(held >> bits) & 31]);
            }
            held &= (1 << bits) - 1;
        }
        if (bits > 0) text.Append(alphabet[(held << (5 - bits)) & 31]);
        return text.ToString();
    }

    /// <summary>The address an authenticator app reads from the picture. It carries the secret.</summary>
    public static string Uri(string app, string username, string secret)
    {
        var issuer = System.Uri.EscapeDataString(app);
        return $"otpauth://totp/{issuer}:{System.Uri.EscapeDataString(username)}?secret={secret}&issuer={issuer}&algorithm=SHA1&digits={Digits}&period={StepSeconds}";
    }
}
