using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Auth;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.BankFeed.BankFeedApp;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// The admin bank feed API (docs/SPEC.md 4.17): <c>GET /api/bank-feed</c> and <c>POST /api/bank-feed/keys</c>. Admin only; making or replacing keys needs a fresh sign-in, checked after the cheaper
/// refusals; every write is one save with the tokens of its own read. These are instance settings, not budget data.
/// </summary>
public class BankFeedAdminTests
{
    private const string NotKept = "Bank feed keys cannot be made until the server keeps its signing keys. Set DATA_DIR to a kept volume first.";
    private const string Exists = "Replacing the keys stops every bank connection made with the old ones until each is made again. A key you pasted into openfeed must be pasted again.";
    private const string Unreadable = "The bank feed keys can no longer be read. Set it up again.";
    private const string Changed = "Bank feed settings were changed in the meantime. Reload and try again.";
    private const string NotHttps = "This key address is not HTTPS, so openfeed cannot use it. Open Settings through your public HTTPS address, or paste the public key into openfeed instead.";
    private static async Task<JsonObject> ReadAsync(HttpClient client) => await Json(await client.GetAsync("/api/bank-feed"));

    // ---------- who may call ----------

    [Fact]
    public async Task A_member_gets_403_on_the_admin_routes()
    {
        await using var app = Start();
        var member = await app.MemberAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/bank-feed")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostKeys(member, false)).StatusCode);
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.ClientKey));
    }

    [Fact]
    public async Task Anonymous_callers_get_401_on_the_admin_routes()
    {
        await using var app = Start(testAuth: false);
        var anonymous = app.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/bank-feed")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostKeys(anonymous, false)).StatusCode);
    }

    [Fact]
    public async Task Making_keys_with_no_user_row_is_401()
    {
        await using var app = Start();
        var fixedAdmin = app.Client(); // the test admin, who has no user row

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostKeys(fixedAdmin, false)).StatusCode);
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.ClientKey));
    }

    // ---------- GET ----------

    [Fact]
    public async Task The_read_says_what_is_stored_and_carries_the_servers_words()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();

        var read = await ReadAsync(admin);

        Assert.Equal(
            ["keys", "keysInDataDir", "jwksUrl", "jwksText", "addressWarning",
                "keysExistQuestion", "keysNotKeptText", "keysUnreadableText", "clientId", "appId", "connectReady"],
            read.Select(p => p.Key));
        Assert.Equal("none", (string?)read["keys"]);
        Assert.True((bool)read["keysInDataDir"]!);
        Assert.Equal("https://localhost/.well-known/jwks.json", (string?)read["jwksUrl"]);
        Assert.Null(read["jwksText"]);
        Assert.Equal(Exists, (string?)read["keysExistQuestion"]);
        Assert.Equal(NotKept, (string?)read["keysNotKeptText"]);
        Assert.Equal(Unreadable, (string?)read["keysUnreadableText"]);
    }

    [Fact]
    public async Task The_key_address_and_its_warning_come_from_the_request()
    {
        // The warning's rule is a table in PublicAddressTests; this checks the read builds both from the request.
        await using var app = Start();
        var read = await ReadAsync(app.Client("http://budget.example.net"));

        Assert.Equal(NotHttps, (string?)read["addressWarning"]);
        Assert.Equal("http://budget.example.net/.well-known/jwks.json", (string?)read["jwksUrl"]);
    }

    // ---------- the key to paste ----------

    [Fact]
    public async Task The_key_to_paste_is_exactly_the_key_set_the_key_address_serves_and_changes_with_a_replace()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        var anonymous = app.Client();

        var made = await Json(await PostKeys(admin, false));
        var served = await anonymous.GetStringAsync("/.well-known/jwks.json");
        Assert.Equal(served, (string?)made["jwksText"]);
        Assert.Equal(served, (string?)(await ReadAsync(admin))["jwksText"]);

        var replaced = await Json(await PostKeys(admin, true));
        var servedAfter = await anonymous.GetStringAsync("/.well-known/jwks.json");
        Assert.NotEqual(served, servedAfter);
        Assert.Equal(servedAfter, (string?)replaced["jwksText"]);
    }

    [Fact]
    public async Task The_key_to_paste_holds_the_client_keys_public_half_only()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        await Json(await PostKeys(admin, false));

        var set = JsonNode.Parse((string)(await ReadAsync(admin))["jwksText"]!)!.AsObject();
        var key = Assert.Single(set["keys"]!.AsArray())!.AsObject();
        Assert.Equal(["kty", "use", "alg", "kid", "n", "e"], key.Select(p => p.Key));
        Assert.Equal(await app.ModulusAsync(BankFeedSettingKeys.ClientKey), (string?)key["n"]);
        Assert.DoesNotContain(await app.ModulusAsync(BankFeedSettingKeys.DpopKey), set.ToJsonString());
    }

    [Fact]
    public async Task There_is_no_key_to_paste_while_the_keys_are_unreadable()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        await app.SetRowsAsync((BankFeedSettingKeys.ClientKey, app.Protect([1, 2, 3])), (BankFeedSettingKeys.DpopKey, app.Protect([4, 5, 6])));

        var read = await ReadAsync(admin);

        Assert.Equal("unreadable", (string?)read["keys"]);
        Assert.Null(read["jwksText"]);
    }

    // ---------- the privacy notice and operator, removed (owner, 17 December 2026) ----------

    [Fact]
    public async Task The_server_has_no_privacy_notice_or_operator_write()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();

        // /privacy is no route of its own: the web client answers it, as any path no route takes.
        Assert.Contains(WebClientMarker, await app.Client().GetStringAsync("/privacy"));
        var put = await admin.PutAsJsonAsync("/api/bank-feed/operator", new { operatorName = "Alex Example", operatorContact = "alex@example.net" });
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Null(await app.RowAsync("operator_name"));
    }

    [Fact]
    public async Task Stored_operator_rows_are_left_alone_and_read_by_nothing()
    {
        // Rows saved before the notice was removed stay as they are (no migration, no start-up step) and nothing shows them.
        await using var app = Start();
        var admin = await app.AdminAsync();
        await app.SetRowsAsync(("operator_name", "Quentin Leftover"), ("operator_contact", "quentin.leftover@example.net"));

        await Json(await PostKeys(admin, false));
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/bank-feed/app", new { clientId = "", appId = "" })).StatusCode);
        var read = (await ReadAsync(admin)).ToJsonString();

        Assert.DoesNotContain("Quentin", read);
        Assert.DoesNotContain("quentin.leftover", read);
        Assert.Equal("Quentin Leftover", await app.RowAsync("operator_name"));
        Assert.Equal("quentin.leftover@example.net", await app.RowAsync("operator_contact"));
    }

    // ---------- POST keys ----------

    [Fact]
    public async Task Set_up_needs_a_fresh_sign_in_and_stores_nothing_without_one()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();

        var response = await PostKeys(admin, false, password: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("password", (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["freshSignIn"]);
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.ClientKey));
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.DpopKey));
    }

    [Fact]
    public async Task Set_up_with_the_password_makes_both_keys_and_answers_what_the_read_answers()
    {
        await using var app = Start(testAuth: true);
        var admin = await app.AdminAsync();

        var made = await Json(await PostKeys(admin, false));

        Assert.Equal("ready", (string?)made["keys"]);
        Assert.Equal((await ReadAsync(admin)).ToJsonString(), made.ToJsonString());
        var client = await app.RowAsync(BankFeedSettingKeys.ClientKey);
        var dpop = await app.RowAsync(BankFeedSettingKeys.DpopKey);
        Assert.NotNull(client);
        Assert.NotNull(dpop);
        Assert.True(client!.Length <= 4000 && dpop!.Length <= 4000, $"Protected keys take {client.Length} and {dpop!.Length} characters.");
        Assert.NotEqual(await app.ModulusAsync(BankFeedSettingKeys.ClientKey), await app.ModulusAsync(BankFeedSettingKeys.DpopKey));
        using (var key = await app.PrivateKeyAsync(BankFeedSettingKeys.ClientKey)) Assert.Equal(2048, key.KeySize);
        using (var key = await app.PrivateKeyAsync(BankFeedSettingKeys.DpopKey)) Assert.Equal(2048, key.KeySize);
        Assert.Single(app.Logs.Lines, l => l.Contains("Bank feed keys created", StringComparison.Ordinal) && l.Contains(app.AdminId.ToString()));
    }

    [Fact]
    public async Task Keys_not_kept_with_no_password_is_409_not_kept_and_nothing_is_stored()
    {
        await using var app = Start(keysKept: false);
        var admin = await app.AdminAsync();
        Assert.False((bool)(await ReadAsync(admin))["keysInDataDir"]!);

        var response = await PostKeys(admin, false, password: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_keys_not_kept", await Code(response));
        Assert.Equal(NotKept, await Detail(response));
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.ClientKey));
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.DpopKey));

        var withPassword = await PostKeys(admin, false);
        Assert.Equal("bank_feed_keys_not_kept", await Code(withPassword));
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.ClientKey));
    }

    [Fact]
    public async Task Keys_not_kept_is_judged_before_keys_that_exist()
    {
        await using var app = Start(keysKept: false);
        var admin = await app.AdminAsync();
        await app.SeedReadyKeysAsync();

        var response = await PostKeys(admin, false, password: null);

        Assert.Equal("bank_feed_keys_not_kept", await Code(response));
    }

    [Fact]
    public async Task Existing_keys_without_replace_are_409_before_the_fresh_sign_in_and_change_nothing()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        await Json(await PostKeys(admin, false));
        var client = await app.RowAsync(BankFeedSettingKeys.ClientKey);
        var dpop = await app.RowAsync(BankFeedSettingKeys.DpopKey);

        foreach (var password in new[] { null, AdminPassword })
        {
            var response = await PostKeys(admin, false, password);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("bank_feed_keys_exist", await Code(response));
            Assert.Equal(Exists, await Detail(response));
        }
        Assert.Equal(client, await app.RowAsync(BankFeedSettingKeys.ClientKey));
        Assert.Equal(dpop, await app.RowAsync(BankFeedSettingKeys.DpopKey));
    }

    [Fact]
    public async Task Replace_needs_a_fresh_sign_in_then_replaces_both_keys_and_the_next_key_set_hit_carries_the_new_one()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        await Json(await PostKeys(admin, false));
        var oldClient = await app.ModulusAsync(BankFeedSettingKeys.ClientKey);
        var oldDpop = await app.ModulusAsync(BankFeedSettingKeys.DpopKey);
        var anonymous = app.Client();
        Assert.Equal(oldClient, (string?)(await Json(await anonymous.GetAsync("/.well-known/jwks.json")))["keys"]![0]!["n"]);

        Assert.Equal(HttpStatusCode.Forbidden, (await PostKeys(admin, true, password: null)).StatusCode);
        Assert.Equal(oldClient, await app.ModulusAsync(BankFeedSettingKeys.ClientKey));

        var replaced = await Json(await PostKeys(admin, true));
        Assert.Equal("ready", (string?)replaced["keys"]);
        var newClient = await app.ModulusAsync(BankFeedSettingKeys.ClientKey);
        Assert.NotEqual(oldClient, newClient);
        Assert.NotEqual(oldDpop, await app.ModulusAsync(BankFeedSettingKeys.DpopKey));
        Assert.Equal(newClient, (string?)(await Json(await anonymous.GetAsync("/.well-known/jwks.json")))["keys"]![0]!["n"]);
        Assert.Single(app.Logs.Lines, l => l.Contains("Bank feed keys replaced", StringComparison.Ordinal) && l.Contains(app.AdminId.ToString()));
    }

    [Fact]
    public async Task A_pair_that_is_not_whole_and_readable_reads_unreadable_404s_and_is_remade_without_replace()
    {
        // Seeded straight into the database: the API cannot make these shapes. One host for every state.
        await using var app = Start();
        var admin = await app.AdminAsync();
        using var good = RSA.Create(2048);
        using var small = RSA.Create(1024);
        var other = app.Service<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>().CreateProtector("Other.Purpose");
        var states = new (string Name, Func<(string? Client, string? Dpop)> Rows)[]
        {
            ("client row only", () => (app.Protect(good.ExportPkcs8PrivateKey()), null)),
            ("dpop row only", () => (null, app.Protect(good.ExportPkcs8PrivateKey()))),
            ("does not unprotect", () => (app.Protect(good.ExportPkcs8PrivateKey()), "CfDJ8-not-a-protected-value")),
            ("not a key", () => (app.Protect(good.ExportPkcs8PrivateKey()), app.Protect(System.Text.Encoding.UTF8.GetBytes("plain bytes, not a key")))),
            ("1024-bit key", () => (app.Protect(small.ExportPkcs8PrivateKey()), app.Protect(good.ExportPkcs8PrivateKey()))),
            ("other purpose", () => (app.Protect(good.ExportPkcs8PrivateKey()),
                Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(other.Protect(good.ExportPkcs8PrivateKey())))),
        };

        var replaced = 0;
        foreach (var (name, rows) in states)
        {
            var (client, dpop) = rows();
            await app.SetRowsAsync((BankFeedSettingKeys.ClientKey, client), (BankFeedSettingKeys.DpopKey, dpop));

            Assert.True("unreadable" == (string?)(await ReadAsync(admin))["keys"], name);
            Assert.True((await app.Client().GetAsync("/.well-known/jwks.json")).StatusCode == HttpStatusCode.NotFound, name);

            var remade = await PostKeys(admin, false);
            Assert.True(remade.StatusCode == HttpStatusCode.OK, $"{name}: {(int)remade.StatusCode} {await remade.Content.ReadAsStringAsync()}");
            Assert.True("ready" == (string?)(await Json(remade))["keys"], name);
            Assert.True((await app.Client().GetAsync("/.well-known/jwks.json")).StatusCode == HttpStatusCode.OK, name);
            Assert.True(++replaced == app.Logs.Lines.Count(l => l.Contains("Bank feed keys replaced", StringComparison.Ordinal)), name);
        }
    }

    [Fact]
    public async Task Two_set_ups_racing_answer_409_bank_feed_changed_for_the_later_one()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        var hook = new SaveHook(db => db.ChangeTracker.Entries<Setting>().Any(e => e.State == EntityState.Added && e.Entity.Key == BankFeedSettingKeys.ClientKey),
            () => app.SeedReadyKeysAsync());
        app.Host.Interceptors.Add(hook);

        var response = await PostKeys(admin, false);

        Assert.True(hook.Ran);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_changed", await Code(response));
    }

    // ---------- logs ----------

    [Fact]
    public async Task Nothing_logs_a_key()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        await Json(await PostKeys(admin, false));
        var replacedPair = new[]
        {
            await app.ModulusAsync(BankFeedSettingKeys.ClientKey), await app.ModulusAsync(BankFeedSettingKeys.DpopKey),
            (await app.RowAsync(BankFeedSettingKeys.ClientKey))!, (await app.RowAsync(BankFeedSettingKeys.DpopKey))!,
        };
        await Json(await PostKeys(admin, true));
        var anonymous = app.Client();
        var key = (await Json(await anonymous.GetAsync("/.well-known/jwks.json")))["keys"]![0]!;
        var current = new[]
        {
            (string)key["n"]!, (string)key["kid"]!,
            await app.ModulusAsync(BankFeedSettingKeys.ClientKey), await app.ModulusAsync(BankFeedSettingKeys.DpopKey),
            (await app.RowAsync(BankFeedSettingKeys.ClientKey))!, (await app.RowAsync(BankFeedSettingKeys.DpopKey))!,
        };
        await app.SetRowsAsync((BankFeedSettingKeys.DpopKey, app.Protect([9, 9, 9])));
        await anonymous.GetAsync("/.well-known/jwks.json");
        await ReadAsync(admin);

        var logs = app.Logs.All;
        Assert.Contains("Bank feed keys replaced", logs); // the capture is live
        foreach (var secret in replacedPair.Concat(current))
            Assert.DoesNotContain(secret, logs);
    }
}
