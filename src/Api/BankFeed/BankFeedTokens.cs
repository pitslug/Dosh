using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// Protects a connection's refresh token for storage (docs/SPEC.md 4.18): Data Protection with <see cref="Purpose"/>,
/// stored base64url. The token itself is never logged, returned or put in an address.
/// </summary>
public sealed class BankFeedTokens(IDataProtectionProvider dataProtection)
{
    public const string Purpose = "Budgeting.BankFeed.Tokens.v1";

    private IDataProtector Protector => dataProtection.CreateProtector(Purpose);

    public string Protect(string token) => WebEncoders.Base64UrlEncode(Protector.Protect(Encoding.UTF8.GetBytes(token)));

    /// <summary>The token, or null when the stored text cannot be read (a damaged value, or a key ring that lost its key).</summary>
    public string? Unprotect(string stored)
    {
        try
        {
            return Encoding.UTF8.GetString(Protector.Unprotect(WebEncoders.Base64UrlDecode(stored)));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
