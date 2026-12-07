using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// The <c>private_key_jwt</c> client assertion openfeed's PAR and token endpoints take (docs/SPEC.md 4.18): PS256 with the
/// client key, header <c>{alg, typ: "JWT", kid}</c>, claims <c>iss</c> and <c>sub</c> the client ID, <c>aud</c> the issuer
/// (never an endpoint address: openfeed answers <c>invalid_client</c> to that), a fresh <c>jti</c>, <c>iat</c> now and
/// <c>exp</c> 60 seconds later. A new one is made for every request; none is ever kept or reused.
/// </summary>
public static class ClientAssertion
{
    public const string Type = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    public static string Create(RSA key, string kid, string clientId, string issuer, DateTimeOffset now, Guid jti)
    {
        var iat = now.ToUnixTimeSeconds();
        var header = new JsonObject { ["alg"] = Jws.Algorithm, ["typ"] = "JWT", ["kid"] = kid };
        var claims = new JsonObject
        {
            ["iss"] = clientId,
            ["sub"] = clientId,
            ["aud"] = issuer,
            ["jti"] = jti.ToString("D"),
            ["iat"] = iat,
            ["exp"] = iat + (long)Lifetime.TotalSeconds,
        };
        return Jws.Sign(key, header, claims);
    }
}

/// <summary>A compact JWS signed PS256 (RSASSA-PSS, SHA-256), built by hand: base64url without padding.</summary>
internal static class Jws
{
    public const string Algorithm = "PS256";

    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Sign(RSA key, JsonObject header, JsonObject payload)
    {
        var signingInput = Encode(header) + "." + Encode(payload);
        var signature = key.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        return signingInput + "." + WebEncoders.Base64UrlEncode(signature);
    }

    private static string Encode(JsonObject json) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(json.ToJsonString(Plain)));
}
