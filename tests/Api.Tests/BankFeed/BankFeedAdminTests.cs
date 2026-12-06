using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Budgeting.Api.Tests.BankFeed.BankFeedApp;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// The admin bank feed API (docs/PLAN-next.md): <c>GET /api/bank-feed</c>, <c>PUT /api/bank-feed/operator</c> and
/// <c>POST /api/bank-feed/keys</c>. Admin only; making or replacing keys needs a fresh sign-in, checked after the cheaper
/// refusals; every write is one save with the tokens of its own read. These are instance settings, not budget data.
/// </summary>
public class BankFeedAdminTests
{
    private const string NotKept = "Bank feed keys cannot be made while the signing keys are not being kept in the data directory: they could not be read back after a restart. Set DATA_DIR to a kept volume first.";
    private const string Exists = "Bank feed keys already exist. Replacing them stops any bank connection made with the old ones until it is made again.";
    private const string Unreadable = "The bank feed keys can no longer be read. Set it up again.";
    private const string Changed = "Bank feed settings were changed in the meantime. Reload and try again.";
    private const string NotHttps = "These addresses are not HTTPS. openfeed needs addresses it can reach over HTTPS: open Settings through your public address.";
    private const string NotPublic = "This address is not a public address. openfeed needs addresses it can reach over HTTPS: open Settings through your public address.";

    private static Task<HttpResponseMessage> PutOperator(HttpClient client, string? name, string? contact) =>
        client.PutAsJsonAsync("/api/bank-feed/operator", new { operatorName = name, operatorContact = contact });

    private static async Task<JsonObject> ReadAsync(HttpClient client) => await Json(await client.GetAsync("/api/bank-feed"));

    // ---------- who may call ----------

    [Fact]
    public async Task A_member_gets_403_on_all_three_admin_routes()
    {
        await using var app = Start();
        var member = await app.MemberAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/bank-feed")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutOperator(member, "Alex Example", "alex@example.net")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostKeys(member, false)).StatusCode);
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.OperatorName));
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
            ["operatorName", "operatorContact", "privacyLive", "keys", "keysInDataDir", "privacyUrl", "jwksUrl", "addressWarning",
                "keysExistQuestion", "keysNotKeptText", "keysUnreadableText"],
            read.Select(p => p.Key));
        Assert.Equal("", (string?)read["operatorName"]);
        Assert.Equal("", (string?)read["operatorContact"]);
        Assert.False((bool)read["privacyLive"]!);
        Assert.Equal("none", (string?)read["keys"]);
        Assert.True((bool)read["keysInDataDir"]!);
        Assert.Equal("https://localhost/privacy", (string?)read["privacyUrl"]);
        Assert.Equal("https://localhost/.well-known/jwks.json", (string?)read["jwksUrl"]);
        Assert.Equal(Exists, (string?)read["keysExistQuestion"]);
        Assert.Equal(NotKept, (string?)read["keysNotKeptText"]);
        Assert.Equal(Unreadable, (string?)read["keysUnreadableText"]);
    }

    [Theory]
    [InlineData("https://budget.example.net", null)]
    [InlineData("http://budget.example.net", NotHttps)]
    [InlineData("https://localhost", NotPublic)]
    [InlineData("https://budget", NotPublic)]
    [InlineData("https://192.168.1.20", NotPublic)]
    [InlineData("https://[fd00::1]", NotPublic)]
    [InlineData("https://203.0.113.10", null)]
    [InlineData("http://10.0.0.5", NotPublic)] // both hold: "not a public address" wins
    [InlineData("http://localhost:5080", NotPublic)]
    public async Task The_address_warning_judges_the_scheme_and_the_host_and_never_echoes_the_host(string baseAddress, string? expected)
    {
        await using var app = Start();
        var read = await ReadAsync(app.Client(baseAddress));

        Assert.Equal(expected, (string?)read["addressWarning"]);
        Assert.Equal(baseAddress + "/privacy", (string?)read["privacyUrl"]);
        Assert.Equal(baseAddress + "/.well-known/jwks.json", (string?)read["jwksUrl"]);
    }

    // ---------- PUT operator ----------

    [Fact]
    public async Task Saving_the_operator_publishes_the_notice_and_clearing_both_withdraws_it_on_the_next_hit()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();

        var saved = await Json(await PutOperator(admin, "  Alex Example  ", " alex@example.net "));
        Assert.Equal("Alex Example", (string?)saved["operatorName"]);
        Assert.Equal("alex@example.net", (string?)saved["operatorContact"]);
        Assert.True((bool)saved["privacyLive"]!);
        Assert.Equal("Alex Example", await app.RowAsync(BankFeedSettingKeys.OperatorName));
        Assert.Equal(HttpStatusCode.OK, (await app.Client().GetAsync("/privacy")).StatusCode);

        var cleared = await Json(await PutOperator(admin, " ", ""));
        Assert.False((bool)cleared["privacyLive"]!);
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.OperatorName));
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.OperatorContact));
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/privacy")).StatusCode);
    }

    public static TheoryData<string, string, string> Refused() => new()
    {
        { "Alex Example", "", "Fill in both the name and the contact email, or clear both." },
        { "", "alex@example.net", "Fill in both the name and the contact email, or clear both." },
        { new string('a', 101), "alex@example.net", "Use a name of at most 100 characters." },
        { "Alex\u0007Example", "alex@example.net", "The name cannot hold control or formatting characters." },
        { "Alex‮Example", "alex@example.net", "The name cannot hold control or formatting characters." },
        { "Alex​Example", "alex@example.net", "The name cannot hold control or formatting characters." },
        { "Alex Example", "not-an-email", "The contact must be an email address, such as alex@example.net." },
        { "Alex Example", "alex@example", "The contact must be an email address, such as alex@example.net." },
        { "Alex Example", "alex@@example.net", "The contact must be an email address, such as alex@example.net." },
        { "Alex Example", "a@b@example.net", "The contact must be an email address, such as alex@example.net." },
        { "Alex Example", "alex ex@example.net", "The contact must be an email address, such as alex@example.net." },
        { "Alex Example", "@example.net", "The contact must be an email address, such as alex@example.net." },
        { "Alex Example", "alex@", "The contact must be an email address, such as alex@example.net." },
        { "Alex Example", "alex@example.net\u0001", "The contact must be an email address, such as alex@example.net." },
        { "Alex Example", new string('a', 243) + "@example.net", "Use a contact email of at most 254 characters." },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task An_operator_that_breaks_a_rule_is_refused_with_operator_invalid_and_nothing_saved(string name, string contact, string detail)
    {
        await using var app = Start();
        var response = await PutOperator(await app.AdminAsync(), name, contact);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("operator_invalid", (string?)body["code"]);
        Assert.Equal(detail, (string?)body["detail"]);
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.OperatorName));
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.OperatorContact));
    }

    [Theory]
    [InlineData(100, 254)]
    [InlineData(1, 5)]
    public async Task The_longest_and_shortest_operator_values_are_accepted(int nameLength, int contactLength)
    {
        await using var app = Start();
        var contact = new string('a', contactLength - 4) + "@b.c";
        var response = await PutOperator(await app.AdminAsync(), new string('N', nameLength), contact);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(contact, await app.RowAsync(BankFeedSettingKeys.OperatorContact));
        Assert.Equal(new string('N', nameLength), await app.RowAsync(BankFeedSettingKeys.OperatorName));
    }

    [Fact]
    public async Task A_PUT_that_changes_nothing_saves_nothing_and_logs_no_event()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        Assert.Equal(HttpStatusCode.OK, (await PutOperator(admin, "Alex Example", "alex@example.net")).StatusCode);
        Assert.Single(app.Logs.Lines, l => l.Contains("Bank feed operator changed", StringComparison.Ordinal));
        var saves = new SaveCounter();
        app.Host.Interceptors.Add(saves);

        Assert.Equal(HttpStatusCode.OK, (await PutOperator(admin, " Alex Example", "alex@example.net ")).StatusCode); // the same once trimmed
        Assert.Equal(0, saves.Count);
        Assert.Single(app.Logs.Lines, l => l.Contains("Bank feed operator changed", StringComparison.Ordinal));

        Assert.Equal(HttpStatusCode.OK, (await PutOperator(admin, "", "")).StatusCode);
        Assert.Equal(1, saves.Count);
        Assert.Equal(2, app.Logs.Lines.Count(l => l.Contains("Bank feed operator changed", StringComparison.Ordinal)));

        Assert.Equal(HttpStatusCode.OK, (await PutOperator(admin, "", "")).StatusCode); // clearing what is already clear
        Assert.Equal(1, saves.Count);
        Assert.Equal(2, app.Logs.Lines.Count(l => l.Contains("Bank feed operator changed", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Two_first_writes_racing_on_the_operator_rows_answer_409_bank_feed_changed()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        var hook = new SaveHook(db => db.ChangeTracker.Entries<Setting>().Any(e => e.State == EntityState.Added && e.Entity.Key == BankFeedSettingKeys.OperatorName),
            () => app.SetOperatorAsync("Someone Else", "else@example.net"));
        app.Host.Interceptors.Add(hook);

        var response = await PutOperator(admin, "Alex Example", "alex@example.net");

        Assert.True(hook.Ran);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_changed", await Code(response));
        Assert.Equal(Changed, await Detail(response));
        Assert.Equal("Someone Else", await app.RowAsync(BankFeedSettingKeys.OperatorName));
    }

    [Fact]
    public async Task A_write_over_a_value_changed_since_it_was_read_answers_409_bank_feed_changed()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        await app.SetOperatorAsync("Alex Example", "alex@example.net");
        var hook = new SaveHook(db => db.ChangeTracker.Entries<Setting>().Any(e => e.State == EntityState.Modified),
            () => app.Db(async db =>
            {
                var row = await db.Set<Setting>().SingleAsync(s => s.Key == BankFeedSettingKeys.OperatorName);
                row.Value = "Someone Else";
                await db.SaveChangesAsync();
            }));
        app.Host.Interceptors.Add(hook);

        var response = await PutOperator(admin, "Robin Sample", "robin@example.net");

        Assert.True(hook.Ran);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_changed", await Code(response));
        Assert.Equal("Someone Else", await app.RowAsync(BankFeedSettingKeys.OperatorName));
        Assert.Equal("alex@example.net", await app.RowAsync(BankFeedSettingKeys.OperatorContact));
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

    public static TheoryData<string> MixedStates() => new() { "client row only", "dpop row only", "does not unprotect", "not a key", "1024-bit key", "other purpose" };

    [Theory]
    [MemberData(nameof(MixedStates))]
    public async Task A_pair_that_is_not_whole_and_readable_reads_unreadable_404s_and_is_remade_without_replace(string state)
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        using var good = RSA.Create(2048);
        using var small = RSA.Create(1024);
        var goodText = app.Protect(good.ExportPkcs8PrivateKey());
        (string? Client, string? Dpop) pair = state switch
        {
            "client row only" => (goodText, null),
            "dpop row only" => (null, goodText),
            "does not unprotect" => (goodText, "CfDJ8-not-a-protected-value"),
            "not a key" => (goodText, app.Protect(System.Text.Encoding.UTF8.GetBytes("plain bytes, not a key"))),
            "1024-bit key" => (app.Protect(small.ExportPkcs8PrivateKey()), goodText),
            "other purpose" => (goodText, Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(
                app.Service<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>().CreateProtector("Other.Purpose").Protect(good.ExportPkcs8PrivateKey()))),
            _ => throw new ArgumentOutOfRangeException(nameof(state)),
        };
        await app.SetRowsAsync((BankFeedSettingKeys.ClientKey, pair.Client), (BankFeedSettingKeys.DpopKey, pair.Dpop));

        var read = await ReadAsync(admin);
        Assert.Equal("unreadable", (string?)read["keys"]);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/.well-known/jwks.json")).StatusCode);

        var remade = await Json(await PostKeys(admin, false));
        Assert.Equal("ready", (string?)remade["keys"]);
        Assert.Equal(HttpStatusCode.OK, (await app.Client().GetAsync("/.well-known/jwks.json")).StatusCode);
        Assert.Single(app.Logs.Lines, l => l.Contains("Bank feed keys replaced", StringComparison.Ordinal));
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
    public async Task Nothing_logs_a_key_or_an_operator_value()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        await Json(await PutOperator(admin, "Quentin Logcheck", "quentin.logcheck@example.net"));
        await Json(await PostKeys(admin, false));
        await Json(await PostKeys(admin, true));
        var anonymous = app.Client();
        await anonymous.GetStringAsync("/privacy");
        var key = (await Json(await anonymous.GetAsync("/.well-known/jwks.json")))["keys"]![0]!;
        await app.SetRowsAsync((BankFeedSettingKeys.DpopKey, app.Protect([9, 9, 9])));
        await anonymous.GetAsync("/.well-known/jwks.json");
        await ReadAsync(admin);

        var logs = app.Logs.All;
        Assert.Contains("Bank feed keys replaced", logs); // the capture is live
        foreach (var secret in new[] { (string)key["n"]!, (string)key["kid"]!, await app.ModulusAsync(BankFeedSettingKeys.ClientKey),
                     (await app.RowAsync(BankFeedSettingKeys.ClientKey))!, "Quentin", "Logcheck", "quentin.logcheck" })
            Assert.DoesNotContain(secret, logs);
    }

    private sealed class SaveCounter : SaveChangesInterceptor
    {
        private int _count;
        public int Count => _count;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } db && db.ChangeTracker.Entries<Setting>().Any()) Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
    }
}
