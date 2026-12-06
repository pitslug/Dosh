using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Auth;
using Microsoft.AspNetCore.WebUtilities;
using static Budgeting.Api.Tests.BankFeed.BankFeedApp;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// <c>GET</c> and <c>HEAD /.well-known/jwks.json</c> (docs/SPEC.md 4.17): anonymous, a 404 of its own until the stored pair is
/// ready, then the client key's public half only, with an RFC 7638 <c>kid</c>. The DPoP key never appears. Every hit reads
/// the two rows; what it unprotects is memoised by the stored text.
/// </summary>
public class BankFeedJwksTests
{
    private const string Path = "/.well-known/jwks.json";

    private static async Task AssertOwn404Async(HttpClient client)
    {
        var get = await client.GetAsync(Path);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.DoesNotContain(WebClientMarker, await get.Content.ReadAsStringAsync());
        Assert.Equal("no-store", get.Headers.CacheControl?.ToString());
        var head = await Head(client, Path);
        Assert.Equal(HttpStatusCode.NotFound, head.StatusCode);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        Assert.Equal("no-store", head.Headers.CacheControl?.ToString());
    }

    private static async Task<JsonObject> OnlyKeyAsync(HttpClient client)
    {
        var response = await client.GetAsync(Path);
        var set = await Json(response);
        var keys = set["keys"]!.AsArray();
        Assert.Single(keys);
        return keys[0]!.AsObject();
    }

    [Fact]
    public async Task Before_set_up_the_key_set_answers_its_own_404_to_GET_and_HEAD()
    {
        await using var app = Start(testAuth: false);
        await AssertOwn404Async(app.Client());
    }

    [Fact]
    public async Task A_ready_pair_publishes_the_client_keys_public_half_to_an_anonymous_caller()
    {
        await using var app = Start(testAuth: false);
        await app.SeedReadyKeysAsync();
        var client = app.Client();

        var response = await client.GetAsync(Path);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());

        var set = JsonNode.Parse(text)!.AsObject();
        Assert.Equal(["keys"], set.Select(p => p.Key));
        var key = Assert.Single(set["keys"]!.AsArray())!.AsObject();
        Assert.Equal(["kty", "use", "alg", "kid", "n", "e"], key.Select(p => p.Key));
        Assert.Equal("RSA", (string?)key["kty"]);
        Assert.Equal("sig", (string?)key["use"]);
        Assert.Equal("PS256", (string?)key["alg"]);
        var n = (string)key["n"]!;
        var e = (string)key["e"]!;
        Assert.DoesNotContain("=", n + e);
        Assert.Equal(await app.ModulusAsync(BankFeedSettingKeys.ClientKey), n);
        Assert.Equal(Thumbprint(n, e), (string?)key["kid"]);

        var head = await Head(client, Path);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/json", head.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-cache", head.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task A_PS256_signature_made_with_the_stored_client_key_verifies_with_the_published_key()
    {
        await using var app = Start(testAuth: false);
        await app.SeedReadyKeysAsync();
        var key = await OnlyKeyAsync(app.Client());

        var data = Encoding.UTF8.GetBytes("header.payload");
        using var signer = await app.PrivateKeyAsync(BankFeedSettingKeys.ClientKey);
        var signature = signer.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

        using var published = RSA.Create(new RSAParameters
        {
            Modulus = WebEncoders.Base64UrlDecode((string)key["n"]!),
            Exponent = WebEncoders.Base64UrlDecode((string)key["e"]!),
        });
        Assert.True(published.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
        Assert.Equal(2048, published.KeySize);
    }

    [Fact]
    public async Task The_DPoP_key_and_every_private_member_are_absent()
    {
        await using var app = Start(testAuth: false);
        await app.SeedReadyKeysAsync();

        var text = await app.Client().GetStringAsync(Path);

        Assert.DoesNotContain(await app.ModulusAsync(BankFeedSettingKeys.DpopKey), text);
        var key = JsonNode.Parse(text)!["keys"]![0]!.AsObject();
        foreach (var member in new[] { "d", "p", "q", "dp", "dq", "qi" })
            Assert.False(key.ContainsKey(member), $"The published key carries the private member {member}.");
    }

    [Fact]
    public async Task Keys_stored_through_a_protector_with_another_purpose_are_unreadable_and_the_key_set_is_404()
    {
        await using var app = Start(testAuth: false);
        var other = app.Service<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>().CreateProtector("Some.Other.Purpose");
        using var client = RSA.Create(2048);
        using var dpop = RSA.Create(2048);
        await app.SetRowsAsync(
            (BankFeedSettingKeys.ClientKey, WebEncoders.Base64UrlEncode(other.Protect(client.ExportPkcs8PrivateKey()))),
            (BankFeedSettingKeys.DpopKey, WebEncoders.Base64UrlEncode(other.Protect(dpop.ExportPkcs8PrivateKey()))));

        await AssertOwn404Async(app.Client());
    }

    [Fact]
    public async Task Anonymous_hits_unprotect_each_stored_value_once_and_make_one_query_each()
    {
        await using var app = Start(testAuth: false);
        await app.SeedReadyKeysAsync();
        var client = app.Client();

        app.Unprotects.Reset();
        app.Queries.Start();
        for (var i = 0; i < 5; i++) await OnlyKeyAsync(client);
        app.Queries.On = false;
        Assert.Equal(2, app.Unprotects.Count); // one per stored value: the client key and the DPoP key
        Assert.Equal(5, app.Queries.Count);

        await app.SeedReadyKeysAsync(); // two new values, as Replace stores
        app.Unprotects.Reset();
        for (var i = 0; i < 5; i++) await OnlyKeyAsync(client);
        Assert.Equal(2, app.Unprotects.Count);
    }

    [Fact]
    public async Task Unreadable_values_are_not_unprotected_again_on_every_hit_and_log_once()
    {
        await using var app = Start(testAuth: false);
        await app.SetRowsAsync((BankFeedSettingKeys.ClientKey, app.Protect([1, 2, 3])), (BankFeedSettingKeys.DpopKey, app.Protect([4, 5, 6])));
        var client = app.Client();

        app.Unprotects.Reset();
        for (var i = 0; i < 4; i++) Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path)).StatusCode);

        Assert.Equal(2, app.Unprotects.Count); // each stored value once
        Assert.Equal(2, app.Logs.Lines.Count(l => l.Contains("Bank feed key could not be read", StringComparison.Ordinal)));
    }
    [Fact]
    public async Task A_failed_unprotect_is_tried_again_after_a_short_while_so_a_recovered_key_ring_publishes_again()
    {
        var clock = new ManualClock();
        await using var app = Start(testAuth: false, clock: clock);
        await app.SeedReadyKeysAsync();
        var client = app.Client();

        app.Unprotects.Fail = true; // the key ring cannot read the values: outside state, not the text
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path)).StatusCode);

        // Past the retry time, still failing: tried again, and not logged again.
        clock.Now += BankFeedKeys.UnprotectRetryAfter + TimeSpan.FromSeconds(1);
        app.Unprotects.Reset();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path)).StatusCode);
        Assert.Equal(2, app.Unprotects.Count);
        Assert.Equal(2, app.Logs.Lines.Count(l => l.Contains("Bank feed key could not be read", StringComparison.Ordinal)));
        app.Unprotects.Fail = false;

        // Within the retry time the failure stands, and nothing is unprotected on each hit.
        app.Unprotects.Reset();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path)).StatusCode);
        Assert.Equal(0, app.Unprotects.Count);

        clock.Now += BankFeedKeys.UnprotectRetryAfter + TimeSpan.FromSeconds(1);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Path)).StatusCode);
        Assert.Equal(2, app.Unprotects.Count);
        // Each value was logged once, when first seen failing; the retry logs nothing more.
        Assert.Equal(2, app.Logs.Lines.Count(l => l.Contains("Bank feed key could not be read", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_value_that_unprotects_but_is_not_a_key_stays_judged_after_the_retry_time()
    {
        var clock = new ManualClock();
        await using var app = Start(testAuth: false, clock: clock);
        await app.SetRowsAsync((BankFeedSettingKeys.ClientKey, app.Protect([1, 2, 3])), (BankFeedSettingKeys.DpopKey, app.Protect([4, 5, 6])));
        var client = app.Client();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path)).StatusCode);

        clock.Now += BankFeedKeys.UnprotectRetryAfter + TimeSpan.FromMinutes(5);
        app.Unprotects.Reset();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path)).StatusCode);
        Assert.Equal(0, app.Unprotects.Count); // depends on the text alone: never read again
    }

    [Fact]
    public async Task The_memo_holds_at_most_eight_values_and_forgets_them_all_before_it_would_pass_that()
    {
        await using var app = Start(testAuth: false);
        var dpop = app.Protect([0]);
        var values = Enumerable.Range(1, 8).Select(i => app.Protect([(byte)i])).ToList(); // with dpop, nine distinct values
        var client = app.Client();
        async Task HitAsync(string clientValue)
        {
            await app.SetRowsAsync((BankFeedSettingKeys.ClientKey, clientValue), (BankFeedSettingKeys.DpopKey, dpop));
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path)).StatusCode);
        }

        foreach (var value in values.Take(7)) await HitAsync(value); // eight values held
        app.Unprotects.Reset();
        await HitAsync(values[0]);
        Assert.Equal(0, app.Unprotects.Count); // still held

        await HitAsync(values[7]); // the ninth: the memo empties first
        app.Unprotects.Reset();
        await HitAsync(values[0]);
        Assert.Equal(1, app.Unprotects.Count); // the first value is read again; dpop was held again after the ninth
    }
}
