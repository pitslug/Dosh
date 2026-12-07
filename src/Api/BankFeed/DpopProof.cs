using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// A DPoP proof (RFC 9449, docs/SPEC.md 4.18): PS256 with the DPoP key, header <c>typ: dpop+jwt</c> and the public
/// <c>jwk</c> (<c>kty</c>, <c>n</c>, <c>e</c> only), payload <c>jti</c>, <c>htm</c>, <c>htu</c>, <c>iat</c>, and, when
/// given, <c>ath</c> (base64url SHA-256 of the access token, on data calls) and <c>nonce</c>.
/// </summary>
public static class DpopProof
{
    public const string HeaderName = "DPoP";
    public const string NonceHeaderName = "DPoP-Nonce";

    public static string Create(RSA dpop, HttpMethod method, Uri url, DateTimeOffset now, Guid jti, string? accessToken, string? nonce)
    {
        var parameters = dpop.ExportParameters(includePrivateParameters: false);
        var header = new JsonObject
        {
            ["alg"] = Jws.Algorithm,
            ["typ"] = "dpop+jwt",
            ["jwk"] = new JsonObject
            {
                ["kty"] = "RSA",
                ["n"] = WebEncoders.Base64UrlEncode(parameters.Modulus!),
                ["e"] = WebEncoders.Base64UrlEncode(parameters.Exponent!),
            },
        };
        var payload = new JsonObject
        {
            ["jti"] = jti.ToString("D"),
            ["htm"] = method.Method,
            ["htu"] = Htu(url),
            ["iat"] = now.ToUnixTimeSeconds(),
        };
        if (accessToken is not null) payload["ath"] = Ath(accessToken);
        if (nonce is not null) payload["nonce"] = nonce;
        return Jws.Sign(dpop, header, payload);
    }

    /// <summary>
    /// The request address as <c>htu</c>: scheme, host, the port when it is not the scheme's default, and the path exactly
    /// as it is sent, with no query or fragment. The path is the address's own escaped form, so a raw <c>=</c> (base64
    /// padding in an account id) stays raw, as openfeed requires; nothing here percent-encodes it.
    /// </summary>
    public static string Htu(Uri url)
    {
        var port = url.IsDefaultPort ? "" : ":" + url.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return url.Scheme + "://" + url.Host + port + url.AbsolutePath;
    }

    /// <summary>base64url SHA-256 of the access token's ASCII bytes.</summary>
    public static string Ath(string accessToken) => WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(accessToken)));
}
