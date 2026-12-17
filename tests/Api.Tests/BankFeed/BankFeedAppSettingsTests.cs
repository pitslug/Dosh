using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Budgeting.Api.Tests.BankFeed.BankFeedApp;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// The app IDs in Settings (docs/SPEC.md 4.18 "Set-up"): <c>PUT /api/bank-feed/app</c> and the GET's <c>clientId</c>,
/// <c>appId</c> and <c>connectReady</c>. Instance settings, admin only, one save with the tokens of the request's read.
/// </summary>
public class BankFeedAppSettingsTests
{
    private const string Missing = "Send both the client ID and the App ID. To clear them, send both empty.";
    private const string Shape = "The client ID starts with app- and the App ID is the plain ID openfeed showed beside it. Copy both from openfeed's developer portal.";
    private const string Changed = "Bank feed settings were changed in the meantime. Reload and try again.";

    private static Task<HttpResponseMessage> PutApp(HttpClient client, object body) => client.PutAsJsonAsync("/api/bank-feed/app", body);

    private static Task<HttpResponseMessage> PutApp(HttpClient client, string? clientId, string? appId) => PutApp(client, new { clientId, appId });

    private static async Task<JsonObject> ReadAsync(HttpClient client) => await Json(await client.GetAsync("/api/bank-feed"));

    [Fact]
    public async Task Saving_trims_and_lower_cases_both_IDs_and_the_read_shows_them()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();

        var saved = await Json(await PutApp(admin, "  APP-6F1D2C3B-4A5E-4F60-8A7B-9C0D1E2F3A4B ", " 0B1C2D3E-4F50-4617-8829-3A4B5C6D7E8F"));

        Assert.Equal(StubOpenfeed.ClientId, (string?)saved["clientId"]);
        Assert.Equal(StubOpenfeed.AppId, (string?)saved["appId"]);
        Assert.Equal(StubOpenfeed.ClientId, await app.RowAsync(BankFeedSettingKeys.ClientId));
        Assert.Equal(StubOpenfeed.AppId, await app.RowAsync(BankFeedSettingKeys.AppId));
        var read = await ReadAsync(admin);
        Assert.Equal(StubOpenfeed.ClientId, (string?)read["clientId"]);
        Assert.Equal(StubOpenfeed.AppId, (string?)read["appId"]);
        Assert.Single(app.Logs.Lines, l => l.Contains("Bank feed app IDs changed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_read_shows_empty_IDs_when_none_are_stored()
    {
        await using var app = Start();
        var read = await ReadAsync(await app.AdminAsync());

        Assert.Equal("", (string?)read["clientId"]);
        Assert.Equal("", (string?)read["appId"]);
        Assert.False((bool)read["connectReady"]!);
    }

    [Fact]
    public async Task Both_empty_clears_both()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        await app.SetAppIdsAsync(StubOpenfeed.ClientId, StubOpenfeed.AppId);

        var cleared = await Json(await PutApp(admin, " ", ""));

        Assert.Equal("", (string?)cleared["clientId"]);
        Assert.Equal("", (string?)cleared["appId"]);
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.ClientId));
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.AppId));
    }

    [Fact]
    public async Task A_missing_ID_is_400_with_the_missing_words_and_never_clears()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        await app.SetAppIdsAsync(StubOpenfeed.ClientId, StubOpenfeed.AppId);

        foreach (var body in new object[] { new { }, new { clientId = StubOpenfeed.ClientId }, new { appId = StubOpenfeed.AppId }, new { clientId = (string?)null, appId = "" } })
        {
            var response = await PutApp(admin, body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("bank_feed_app_invalid", await Code(response));
            Assert.Equal(Missing, await Detail(response));
        }
        Assert.Equal(StubOpenfeed.ClientId, await app.RowAsync(BankFeedSettingKeys.ClientId));
        Assert.Equal(StubOpenfeed.AppId, await app.RowAsync(BankFeedSettingKeys.AppId));
    }

    [Theory]
    [InlineData("", StubOpenfeed.AppId)]
    [InlineData(StubOpenfeed.ClientId, "")]
    [InlineData("6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b", StubOpenfeed.AppId)] // no app- prefix
    [InlineData(StubOpenfeed.ClientId, "app-0b1c2d3e-4f50-4617-8829-3a4b5c6d7e8f")] // the client ID's shape in the App ID box
    [InlineData("app-6f1d2c3b4a5e4f608a7b9c0d1e2f3a4b", StubOpenfeed.AppId)] // no hyphens
    [InlineData("app-6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4g", StubOpenfeed.AppId)] // not hex
    [InlineData(StubOpenfeed.ClientId, "0b1c2d3e-4f50-4617-8829-3a4b5c6d7e8f0")] // too long
    [InlineData("app- 6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b", StubOpenfeed.AppId)]
    public async Task An_ID_of_the_wrong_shape_is_400_with_the_shape_words_and_nothing_is_saved(string clientId, string appId)
    {
        await using var app = Start();
        var admin = await app.AdminAsync();

        var response = await PutApp(admin, clientId, appId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bank_feed_app_invalid", await Code(response));
        Assert.Equal(Shape, await Detail(response));
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.ClientId));
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.AppId));
    }

    [Fact]
    public async Task A_write_over_an_ID_changed_since_it_was_read_answers_409_bank_feed_changed()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        await app.SetAppIdsAsync(StubOpenfeed.ClientId, StubOpenfeed.AppId);
        const string other = "app-99999999-9999-4999-8999-999999999999";
        var hook = new SaveHook(db => db.ChangeTracker.Entries<Setting>().Any(e => e.State == EntityState.Modified),
            () => app.Db(async db =>
            {
                var row = await db.Set<Setting>().SingleAsync(s => s.Key == BankFeedSettingKeys.ClientId);
                row.Value = other;
                await db.SaveChangesAsync();
            }));
        app.Host.Interceptors.Add(hook);

        var response = await PutApp(admin, "app-11111111-1111-4111-8111-111111111111", "22222222-2222-4222-8222-222222222222");

        Assert.True(hook.Ran);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_changed", await Code(response));
        Assert.Equal(Changed, await Detail(response));
        Assert.Equal(other, await app.RowAsync(BankFeedSettingKeys.ClientId));
        Assert.Equal(StubOpenfeed.AppId, await app.RowAsync(BankFeedSettingKeys.AppId));
    }

    [Fact]
    public async Task Two_first_writes_racing_on_the_ID_rows_answer_409_bank_feed_changed()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        var hook = new SaveHook(db => db.ChangeTracker.Entries<Setting>().Any(e => e.State == EntityState.Added && e.Entity.Key == BankFeedSettingKeys.ClientId),
            () => app.SetAppIdsAsync("app-99999999-9999-4999-8999-999999999999", "88888888-8888-4888-8888-888888888888"));
        app.Host.Interceptors.Add(hook);

        var response = await PutApp(admin, StubOpenfeed.ClientId, StubOpenfeed.AppId);

        Assert.True(hook.Ran);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_changed", await Code(response));
    }

    [Fact]
    public async Task A_member_gets_403_and_nothing_is_saved()
    {
        await using var app = Start();
        var member = await app.MemberAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await PutApp(member, StubOpenfeed.ClientId, StubOpenfeed.AppId)).StatusCode);
        Assert.Null(await app.RowAsync(BankFeedSettingKeys.ClientId));
    }

    [Fact]
    public async Task Connect_is_ready_only_with_keys_ready_and_both_IDs_stored()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();

        await app.SetAppIdsAsync(StubOpenfeed.ClientId, StubOpenfeed.AppId);
        Assert.False((bool)(await ReadAsync(admin))["connectReady"]!); // no keys

        await app.SeedReadyKeysAsync();
        Assert.True((bool)(await ReadAsync(admin))["connectReady"]!);

        await app.SetAppIdsAsync(StubOpenfeed.ClientId, null);
        Assert.False((bool)(await ReadAsync(admin))["connectReady"]!); // only the client ID

        await app.SetAppIdsAsync(null, StubOpenfeed.AppId);
        Assert.False((bool)(await ReadAsync(admin))["connectReady"]!); // only the App ID

        await app.SetAppIdsAsync(StubOpenfeed.ClientId, StubOpenfeed.AppId);
        await app.SetRowsAsync((BankFeedSettingKeys.DpopKey, "not-a-protected-value"));
        Assert.False((bool)(await ReadAsync(admin))["connectReady"]!); // keys unreadable
    }

    [Fact]
    public async Task A_PUT_that_changes_nothing_saves_nothing_and_logs_no_event()
    {
        await using var app = Start();
        var admin = await app.AdminAsync();
        Assert.Equal(HttpStatusCode.OK, (await PutApp(admin, StubOpenfeed.ClientId, StubOpenfeed.AppId)).StatusCode);
        var saves = new SaveCounter();
        app.Host.Interceptors.Add(saves);

        Assert.Equal(HttpStatusCode.OK, (await PutApp(admin, StubOpenfeed.ClientId.ToUpperInvariant(), " " + StubOpenfeed.AppId)).StatusCode);
        Assert.Equal(0, saves.Count);
        Assert.Single(app.Logs.Lines, l => l.Contains("Bank feed app IDs changed", StringComparison.Ordinal));

        Assert.Equal(HttpStatusCode.OK, (await PutApp(admin, "", "")).StatusCode);
        Assert.Equal(1, saves.Count);
        Assert.Equal(HttpStatusCode.OK, (await PutApp(admin, "", "")).StatusCode); // clearing what is already clear
        Assert.Equal(1, saves.Count);
        Assert.Equal(2, app.Logs.Lines.Count(l => l.Contains("Bank feed app IDs changed", StringComparison.Ordinal)));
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
