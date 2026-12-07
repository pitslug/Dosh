using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Microsoft.AspNetCore.WebUtilities;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>A compact JWS taken apart for a test: header, payload, and a check of its PS256 signature.</summary>
internal sealed record Jwt(JsonObject Header, JsonObject Payload, string SigningInput, byte[] Signature)
{
    public static Jwt Parse(string compact)
    {
        var parts = compact.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.DoesNotContain('=', compact); // base64url without padding
        return new Jwt(
            JsonNode.Parse(WebEncoders.Base64UrlDecode(parts[0]))!.AsObject(),
            JsonNode.Parse(WebEncoders.Base64UrlDecode(parts[1]))!.AsObject(),
            parts[0] + "." + parts[1],
            WebEncoders.Base64UrlDecode(parts[2]));
    }

    public bool VerifiesWith(string n, string e)
    {
        using var rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters { Modulus = WebEncoders.Base64UrlDecode(n), Exponent = WebEncoders.Base64UrlDecode(e) });
        return rsa.VerifyData(Encoding.ASCII.GetBytes(SigningInput), Signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
    }

    public static string[] Names(JsonObject o) => o.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
}

/// <summary>The <c>private_key_jwt</c> client assertion (docs/SPEC.md 4.18): PS256, claims, <c>aud</c> the issuer, 60 seconds.</summary>
public class ClientAssertionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 1, 2, 3, TimeSpan.Zero);
    private static readonly Guid Jti = Guid.Parse("11111111-2222-4333-8444-555555555555");

    [Fact]
    public void The_header_is_PS256_JWT_with_the_kid_and_the_claims_are_exactly_the_six_openfeed_asks_for()
    {
        using var key = RSA.Create(2048);

        var jwt = Jwt.Parse(ClientAssertion.Create(key, "kid-abc", StubOpenfeed.ClientId, StubOpenfeed.Issuer, Now, Jti));

        Assert.Equal(["alg", "kid", "typ"], Jwt.Names(jwt.Header));
        Assert.Equal("PS256", (string?)jwt.Header["alg"]);
        Assert.Equal("JWT", (string?)jwt.Header["typ"]);
        Assert.Equal("kid-abc", (string?)jwt.Header["kid"]);
        Assert.Equal(["aud", "exp", "iat", "iss", "jti", "sub"], Jwt.Names(jwt.Payload));
        Assert.Equal(StubOpenfeed.ClientId, (string?)jwt.Payload["iss"]);
        Assert.Equal(StubOpenfeed.ClientId, (string?)jwt.Payload["sub"]);
        Assert.Equal(Jti.ToString("D"), (string?)jwt.Payload["jti"]);
    }

    [Fact]
    public void The_audience_is_the_issuer_and_never_an_endpoint_address()
    {
        using var key = RSA.Create(2048);

        var jwt = Jwt.Parse(ClientAssertion.Create(key, "kid", StubOpenfeed.ClientId, StubOpenfeed.Issuer, Now, Jti));

        Assert.Equal(StubOpenfeed.Issuer, (string?)jwt.Payload["aud"]);
        Assert.NotEqual(StubOpenfeed.ParEndpoint, (string?)jwt.Payload["aud"]);
        Assert.NotEqual(StubOpenfeed.TokenEndpoint, (string?)jwt.Payload["aud"]);
    }

    [Fact]
    public void It_expires_sixty_seconds_after_it_was_issued()
    {
        using var key = RSA.Create(2048);

        var jwt = Jwt.Parse(ClientAssertion.Create(key, "kid", StubOpenfeed.ClientId, StubOpenfeed.Issuer, Now, Jti));

        Assert.Equal(Now.ToUnixTimeSeconds(), (long)jwt.Payload["iat"]!);
        Assert.Equal(Now.ToUnixTimeSeconds() + 60, (long)jwt.Payload["exp"]!);
    }

    [Fact]
    public async Task The_signature_verifies_with_the_published_client_key_and_the_kid_is_the_published_kid()
    {
        await using var app = BankFeedApp.Start();
        using var signing = await app.SigningAsync();
        var published = app.Service<BankFeedKeys>().Published(await app.RowAsync(BankFeedSettingKeys.ClientKey), await app.RowAsync(BankFeedSettingKeys.DpopKey))!;

        var jwt = Jwt.Parse(ClientAssertion.Create(signing.Client, signing.ClientKid, StubOpenfeed.ClientId, StubOpenfeed.Issuer, Now, Jti));

        Assert.True(jwt.VerifiesWith(published.N, published.E));
        Assert.Equal(published.Kid, (string?)jwt.Header["kid"]);
        Assert.Equal(published.Kid, signing.ClientKid);
    }

    [Fact]
    public async Task Signing_keys_load_only_from_a_ready_pair()
    {
        await using var app = BankFeedApp.Start();
        await app.SeedReadyKeysAsync();
        var keys = app.Service<BankFeedKeys>();
        var client = await app.RowAsync(BankFeedSettingKeys.ClientKey);
        var dpop = await app.RowAsync(BankFeedSettingKeys.DpopKey);
        using var small = RSA.Create(1024);

        Assert.Null(keys.LoadSigning(null, null));
        Assert.Null(keys.LoadSigning(client, null));
        Assert.Null(keys.LoadSigning(client, "not-a-protected-value"));
        Assert.Null(keys.LoadSigning(client, app.Protect(small.ExportPkcs8PrivateKey())));
        using var signing = keys.LoadSigning(client, dpop);
        Assert.NotNull(signing);
        var dpopPublic = signing!.Dpop.ExportParameters(false);
        Assert.Equal(BankFeedApp.Thumbprint(WebEncoders.Base64UrlEncode(dpopPublic.Modulus!), WebEncoders.Base64UrlEncode(dpopPublic.Exponent!)), signing.DpopThumbprint);
    }
}
