using System.Security.Cryptography;
using System.Text;
using Budgeting.Api.BankFeed;
using Microsoft.AspNetCore.WebUtilities;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>DPoP proofs (RFC 9449, docs/SPEC.md 4.18): header, public key only, <c>htu</c>, <c>ath</c>, <c>nonce</c>, signature.</summary>
public class DpopProofTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 1, 2, 3, TimeSpan.Zero);
    private static readonly Guid Jti = Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");
    private static readonly Uri Data = new("https://api.feed.example/v1/banking/accounts/LTmpbiyxCpprM5TA3nTSK_sKPcV-O-h7OEI=/transactions?oldestDate=2026-01-01&limit=1000#frag");

    [Fact]
    public void The_header_is_PS256_dpop_jwt_with_a_public_jwk_holding_kty_n_and_e_only()
    {
        using var key = RSA.Create(2048);

        var compact = DpopProof.Create(key, HttpMethod.Get, Data, Now, Jti, "token", null);
        var jwt = Jwt.Parse(compact);

        Assert.Equal(["alg", "jwk", "typ"], Jwt.Names(jwt.Header));
        Assert.Equal("PS256", (string?)jwt.Header["alg"]);
        Assert.Equal("dpop+jwt", (string?)jwt.Header["typ"]);
        var jwk = jwt.Header["jwk"]!.AsObject();
        Assert.Equal(["e", "kty", "n"], Jwt.Names(jwk));
        Assert.Equal("RSA", (string?)jwk["kty"]);
        foreach (var privateMember in new[] { "d", "p", "q", "dp", "dq", "qi" })
            Assert.False(jwk.ContainsKey(privateMember), privateMember);
        var parameters = key.ExportParameters(false);
        Assert.Equal(WebEncoders.Base64UrlEncode(parameters.Modulus!), (string?)jwk["n"]);
        Assert.Equal(WebEncoders.Base64UrlEncode(parameters.Exponent!), (string?)jwk["e"]);
    }

    [Fact]
    public void The_payload_names_the_method_the_address_without_query_or_fragment_the_time_and_a_fresh_id()
    {
        using var key = RSA.Create(2048);

        var jwt = Jwt.Parse(DpopProof.Create(key, HttpMethod.Get, Data, Now, Jti, null, null));

        Assert.Equal(["htm", "htu", "iat", "jti"], Jwt.Names(jwt.Payload));
        Assert.Equal("GET", (string?)jwt.Payload["htm"]);
        Assert.Equal("https://api.feed.example/v1/banking/accounts/LTmpbiyxCpprM5TA3nTSK_sKPcV-O-h7OEI=/transactions", (string?)jwt.Payload["htu"]);
        Assert.Equal(Now.ToUnixTimeSeconds(), (long)jwt.Payload["iat"]!);
        Assert.Equal(Jti.ToString("D"), (string?)jwt.Payload["jti"]);
    }

    [Theory]
    [InlineData("https://api.feed.example/v1/banking/accounts/abc=/balance", "https://api.feed.example/v1/banking/accounts/abc=/balance")]
    [InlineData("https://api.feed.example/v1/banking/accounts/abc==/transactions?oldestDate=2026-01-01", "https://api.feed.example/v1/banking/accounts/abc==/transactions")]
    [InlineData("https://API.feed.example:443/oauth2/token", "https://api.feed.example/oauth2/token")]
    [InlineData("https://auth.feed.example:8443/oauth2/token#x", "https://auth.feed.example:8443/oauth2/token")]
    public void Htu_keeps_a_raw_equals_sign_in_the_path_and_drops_the_query_and_fragment(string url, string htu)
    {
        Assert.Equal(htu, DpopProof.Htu(new Uri(url)));
        Assert.DoesNotContain("%3D", DpopProof.Htu(new Uri(url)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Ath_is_the_base64url_SHA_256_of_the_access_token()
    {
        using var key = RSA.Create(2048);
        const string token = "invented-access-token-a1b2c3";

        var jwt = Jwt.Parse(DpopProof.Create(key, HttpMethod.Get, Data, Now, Jti, token, null));

        Assert.Equal(WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(token))), (string?)jwt.Payload["ath"]);
    }

    [Fact]
    public void The_nonce_is_present_only_when_given()
    {
        using var key = RSA.Create(2048);

        var without = Jwt.Parse(DpopProof.Create(key, HttpMethod.Post, new Uri(StubOpenfeed.TokenEndpoint), Now, Jti, null, null));
        var with = Jwt.Parse(DpopProof.Create(key, HttpMethod.Post, new Uri(StubOpenfeed.TokenEndpoint), Now, Jti, null, "nonce-1"));

        Assert.False(without.Payload.ContainsKey("nonce"));
        Assert.False(without.Payload.ContainsKey("ath"));
        Assert.Equal("nonce-1", (string?)with.Payload["nonce"]);
        Assert.Equal("POST", (string?)with.Payload["htm"]);
    }

    [Fact]
    public void The_signature_verifies_with_the_key_in_its_own_header()
    {
        using var key = RSA.Create(2048);

        var jwt = Jwt.Parse(DpopProof.Create(key, HttpMethod.Get, Data, Now, Jti, "token", "nonce"));
        var jwk = jwt.Header["jwk"]!.AsObject();

        Assert.True(jwt.VerifiesWith((string)jwk["n"]!, (string)jwk["e"]!));
    }
}
