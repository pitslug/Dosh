using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace Budgeting.Api.BankFeed;

/// <summary>The state of the stored pair of bank feed keys, as one reader judges it.</summary>
public enum BankFeedKeyState
{
    /// <summary>Neither row is stored.</summary>
    None,

    /// <summary>Both rows are stored, both unprotect, and both are RSA PKCS#8 private keys of 2048 bits.</summary>
    Ready,

    /// <summary>Anything else: one row missing, or either fails to unprotect, fails to import or is the wrong size.</summary>
    Unreadable,
}

/// <summary>The public half of an RSA key as JWK members: base64url without padding.</summary>
public sealed record PublicRsaKey(string N, string E)
{
    /// <summary>The RFC 7638 SHA-256 thumbprint: the required members in lexical order, no whitespace, base64url.</summary>
    public string Kid => WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes($$"""{"e":"{{E}}","kty":"RSA","n":"{{N}}"}""")));
}

/// <summary>The pair's state and, when ready, the client key's public half.</summary>
public sealed record BankFeedPair(BankFeedKeyState State, PublicRsaKey? Client);

/// <summary>
/// The bank feed keys (docs/PLAN-next.md, "Stored settings"). Two RSA 2048 private keys, the client authentication key and
/// the DPoP key, stored as PKCS#8 protected by Data Protection with this class's own purpose (as the OIDC client secret is),
/// base64url, in <see cref="BankFeedSettingKeys.ClientKey"/> and <see cref="BankFeedSettingKeys.DpopKey"/>. No <c>kid</c>
/// or date is stored: the <c>kid</c> is the public key's thumbprint.
/// <para>
/// One reader decides the pair's state (<see cref="Judge"/>); every exception from unprotecting or importing is caught
/// there, and nothing else reads the rows' contents. The admin endpoints judge their own read in the request
/// (<see cref="Load"/>). The anonymous key set uses <see cref="Published"/>, which memoises what each stored value yields
/// (its public half, or unreadable) by the value's exact text. An answer that depends on the text alone (a value that does
/// not decode, or unprotects to something that is not one 2048-bit RSA key) is kept: the same text always yields it, so
/// that entry is never stale. A failure to unprotect depends on the Data Protection key ring as well, which can recover,
/// so it is kept only for <see cref="UnprotectRetryAfter"/> and then tried again. A value is unprotected once (or once per
/// retry while it fails), and an unreadable one is logged once, when first seen. The memo holds at most
/// <see cref="MemoLimit"/> entries and is emptied before it would pass that. It is a cache, never state: the rows are read
/// on every hit.
/// </para>
/// </summary>
public sealed class BankFeedKeys(IDataProtectionProvider dataProtection, ILoggerFactory loggers, TimeProvider time)
{
    public const string Purpose = "Budgeting.BankFeed.Keys.v1";
    public const int KeyBits = 2048;
    public const int MemoLimit = 8;

    /// <summary>How long a value that failed to unprotect is answered as unreadable before it is tried again.</summary>
    public static readonly TimeSpan UnprotectRetryAfter = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, Judged> _memo = new(StringComparer.Ordinal);
    private readonly ILogger _logger = loggers.CreateLogger(AppEvents.BankFeedCategory);

    public IDataProtector Protector => dataProtection.CreateProtector(Purpose);

    /// <summary>The pair's state from the two stored values (null when a row is absent), judged afresh.</summary>
    public BankFeedPair Load(string? client, string? dpop) => Judge(client, dpop, text => Read(text, out _, out _));

    /// <summary>The client key's public half when the pair is ready, otherwise null; memoised by stored text.</summary>
    public PublicRsaKey? Published(string? client, string? dpop)
    {
        var pair = Judge(client, dpop, Memoised);
        return pair.State == BankFeedKeyState.Ready ? pair.Client : null;
    }

    /// <summary>Makes a new pair and returns the two values to store.</summary>
    public (string Client, string Dpop) Make()
    {
        using var client = RSA.Create(KeyBits);
        using var dpop = RSA.Create(KeyBits);
        return (Protect(client), Protect(dpop));
    }

    /// <summary>The one rule for the pair's state. Both values are always judged, so each is read (and memoised) once.</summary>
    private static BankFeedPair Judge(string? client, string? dpop, Func<string, PublicRsaKey?> read)
    {
        if (client is null && dpop is null) return new BankFeedPair(BankFeedKeyState.None, null);
        var clientKey = client is null ? null : read(client);
        var dpopKey = dpop is null ? null : read(dpop);
        return clientKey is not null && dpopKey is not null
            ? new BankFeedPair(BankFeedKeyState.Ready, clientKey)
            : new BankFeedPair(BankFeedKeyState.Unreadable, null);
    }

    /// <summary>What a stored value yielded, and when a failure to unprotect it may be tried again (null: never).</summary>
    private sealed record Judged(PublicRsaKey? Key, DateTimeOffset? RetryAt);

    private PublicRsaKey? Memoised(string text)
    {
        var now = time.GetUtcNow();
        var seen = _memo.TryGetValue(text, out var known);
        if (seen && (known!.RetryAt is null || now < known.RetryAt)) return known.Key;
        var key = Read(text, out var failure, out var unprotectFailed);
        if (key is null && !seen) AppEvents.BankFeedKeyUnreadable(_logger, failure ?? "unknown");
        if (!seen && _memo.Count >= MemoLimit) _memo.Clear();
        _memo[text] = new Judged(key, key is null && unprotectFailed ? now + UnprotectRetryAfter : null);
        return key;
    }

    /// <summary>
    /// The public half of a stored value, or null with a failure that is a type name or a fixed word, never a value.
    /// <paramref name="unprotectFailed"/> says the failure was the key ring's, which can change without the text changing.
    /// </summary>
    private PublicRsaKey? Read(string text, out string? failure, out bool unprotectFailed)
    {
        byte[]? plain = null;
        unprotectFailed = false;
        try
        {
            var protectedBytes = WebEncoders.Base64UrlDecode(text);
            try
            {
                plain = Protector.Unprotect(protectedBytes);
            }
            catch
            {
                unprotectFailed = true;
                throw;
            }
            using var rsa = RSA.Create();
            rsa.ImportPkcs8PrivateKey(plain, out var bytesRead);
            if (bytesRead != plain.Length)
            {
                failure = "NotOneKey";
                return null;
            }
            if (rsa.KeySize != KeyBits)
            {
                failure = "WrongKeySize";
                return null;
            }
            var parameters = rsa.ExportParameters(includePrivateParameters: false);
            failure = null;
            return new PublicRsaKey(WebEncoders.Base64UrlEncode(parameters.Modulus!), WebEncoders.Base64UrlEncode(parameters.Exponent!));
        }
        catch (Exception ex)
        {
            failure = ex.GetType().Name;
            return null;
        }
        finally
        {
            if (plain is not null) CryptographicOperations.ZeroMemory(plain);
        }
    }

    private string Protect(RSA rsa)
    {
        var plain = rsa.ExportPkcs8PrivateKey();
        try
        {
            return WebEncoders.Base64UrlEncode(Protector.Protect(plain));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}
