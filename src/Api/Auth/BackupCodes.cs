using System.Security.Cryptography;
using System.Text;

namespace Budgeting.Api.Auth;

/// <summary>
/// The shapes of the two codes a person can type (docs/SPEC.md 4.45), and how a backup code is made, shown and hashed. A
/// backup code is 80 random bits, so a plain SHA-256 is enough even against someone holding a copy of the database.
/// </summary>
public static class BackupCodes
{
    public const int Count = 10;
    public const int Length = 16;
    private const string Alphabet = "0123456789abcdefghjkmnpqrstvwxyz";

    /// <summary>The longest text looked at. Longer is no code, whatever it holds.</summary>
    public const int MaxTyped = 64;

    /// <summary>Ten new codes as they are shown, <c>xxxx-xxxx-xxxx-xxxx</c>.</summary>
    public static IReadOnlyList<string> NewSet()
    {
        var codes = new string[Count];
        for (var i = 0; i < Count; i++)
        {
            var code = RandomNumberGenerator.GetString(Alphabet, Length);
            codes[i] = $"{code[..4]}-{code[4..8]}-{code[8..12]}-{code[12..]}";
        }
        return codes;
    }

    /// <summary>The hash of a code read by <see cref="Read"/>.</summary>
    public static string Hash(string code) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(code)));

    /// <summary>
    /// What was typed, spaces and hyphens ignored: an app's code (six digits), a backup code (16 characters of the alphabet,
    /// case ignored, <c>o</c> read as <c>0</c>, <c>i</c> and <c>l</c> as <c>1</c>), or neither.
    /// </summary>
    public static (string? App, string? Backup) Read(string? typed)
    {
        if (typed is null || typed.Length > MaxTyped) return (null, null);
        var kept = new StringBuilder();
        foreach (var c in typed)
            if (c != '-' && !char.IsWhiteSpace(c)) kept.Append(c);
        if (kept.Length == Totp.Digits)
        {
            var digits = kept.ToString();
            return (digits.All(char.IsAsciiDigit) ? digits : null, null);
        }
        if (kept.Length != Length) return (null, null);
        var code = string.Create(Length, kept, static (into, from) =>
        {
            for (var i = 0; i < into.Length; i++)
                into[i] = (char.IsAsciiLetterUpper(from[i]) ? (char)(from[i] | 0x20) : from[i]) switch { 'o' => '0', 'i' or 'l' => '1', var c => c };
        });
        return (null, code.All(c => Alphabet.Contains(c, StringComparison.Ordinal)) ? code : null);
    }
}
