using System.Text.Json;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Budgets;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// The feed view on the account list (docs/SPEC.md 4.18, after the endpoints table): each account's <c>bankFeed</c> for
/// admins (null for a member), and <c>bankFeedStopped</c> for everyone. All values are synthetic.
/// </summary>
public class BankFeedAccountViewTests
{
    private static async Task<HttpClient> MemberAsync(BankFeedApp app)
    {
        var memberId = await BudgetKit.AddUserAsync(app.Factory.Services, "view.member." + Guid.NewGuid().ToString("N")[..6]);
        await BudgetKit.GrantAsync(app.Factory.Services, memberId, TestHost.DefaultBudgetId);
        return TestHost.As(app.Client(), memberId);
    }

    private static async Task<JsonElement> AccountAsync(HttpClient client, Guid id) => await new TestApi(client).Account(id);

    [Fact]
    public async Task An_admin_sees_the_link_view_and_an_account_with_no_feed_has_none()
    {
        await using var app = BankFeedApp.Start();
        var fed = await PullKit.AccountAsync(app);
        var plain = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var pulledAt = new DateTimeOffset(2026, 12, 6, 23, 0, 0, TimeSpan.Zero);
        var link = await PullKit.LinkAsync(app, connection, fed, "acct-view-1", lastPullAt: pulledAt);
        await app.DbIn(async db =>
        {
            var row = await db.Set<BankLink>().FindAsync(link);
            (row!.BankCurrentCents, row.BankAvailableCents, row.BankLimitCents) = (-2500, 97500, 100000);
            await db.SaveChangesAsync();
        });

        var account = await AccountAsync(app.Client(), fed);

        var feed = account.GetProperty("bankFeed");
        Assert.Equal(("working", "Working.", false), (feed.Str("state"), feed.Str("words"), feed.GetProperty("stopped").GetBoolean()));
        Assert.Equal(pulledAt, feed.GetProperty("lastSyncAt").GetDateTimeOffset());
        var bank = feed.GetProperty("bank");
        Assert.Equal((-2500L, 97500L, 100000L, false), (bank.Cents("currentCents"), bank.Cents("availableCents"), bank.Cents("limitCents"),
            bank.GetProperty("unavailable").GetBoolean()));
        Assert.False(account.GetProperty("bankFeedStopped").GetBoolean());
        Assert.DoesNotContain("acct-view-1", account.GetRawText());

        var none = await AccountAsync(app.Client(), plain);
        Assert.Equal(JsonValueKind.Null, none.GetProperty("bankFeed").ValueKind);
        Assert.False(none.GetProperty("bankFeedStopped").GetBoolean());
    }

    [Fact]
    public async Task The_link_view_names_the_bank_account_from_the_stored_link_and_never_its_id()
    {
        await using var app = BankFeedApp.Start();
        var fed = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, fed, "acct-view-name");

        var feed = (await AccountAsync(app.Client(), fed)).GetProperty("bankFeed");

        Assert.Equal(("Example Bank", "Invented Everyday", "xxxx1234"), (feed.Str("institution"), feed.Str("name"), feed.Str("maskedNumber")));
        Assert.Equal(JsonValueKind.Null, feed.GetProperty("topUpUrl").ValueKind);
        Assert.DoesNotContain("acct-view-name", feed.GetRawText());
    }

    [Fact]
    public async Task Credits_out_carries_the_top_up_address_the_origin_of_the_consent_setting()
    {
        await using var app = BankFeedApp.Start();
        var fed = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app, BankConnectionState.CreditsOut);
        await PullKit.LinkAsync(app, connection, fed, "acct-view-credits");

        var feed = (await AccountAsync(app.Client(), fed)).GetProperty("bankFeed");

        Assert.Equal("creditsOut", feed.Str("state"));
        Assert.Equal("https://app.feed.example/", feed.Str("topUpUrl"));
    }

    [Fact]
    public async Task An_account_read_after_the_first_unprotects_no_key()
    {
        await using var app = BankFeedApp.Start();
        var fed = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, fed, "acct-view-memo");
        Assert.Equal("working", (await AccountAsync(app.Client(), fed)).GetProperty("bankFeed").Str("state"));
        app.Unprotects.Reset();

        var again = await AccountAsync(app.Client(), fed);
        var member = await AccountAsync(await MemberAsync(app), fed);

        Assert.Equal("working", again.GetProperty("bankFeed").Str("state"));
        Assert.False(member.GetProperty("bankFeedStopped").GetBoolean());
        Assert.Equal(0, app.Unprotects.Count);
    }

    [Fact]
    public async Task A_member_gets_no_link_view_but_sees_that_a_feed_stopped()
    {
        await using var app = BankFeedApp.Start();
        var fed = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app, BankConnectionState.SharingStopped);
        await PullKit.LinkAsync(app, connection, fed, "acct-view-2");

        var account = await AccountAsync(await MemberAsync(app), fed);

        Assert.Equal(JsonValueKind.Null, account.GetProperty("bankFeed").ValueKind);
        Assert.True(account.GetProperty("bankFeedStopped").GetBoolean());
        var admin = await AccountAsync(app.Client(), fed);
        Assert.Equal(("sharingStopped", "Sharing was stopped at openfeed."), (admin.GetProperty("bankFeed").Str("state"), admin.GetProperty("bankFeed").Str("words")));
    }

    [Fact]
    public async Task Stopped_follows_the_links_state_and_a_connection_made_with_other_keys()
    {
        await using var app = BankFeedApp.Start();
        var notShared = await PullKit.AccountAsync(app);
        var otherKeys = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var stale = await PullKit.SeedConnectionAsync(app, clientId: "app-00000000-1111-4222-8333-444444444444", grant: "11111111-2222-4333-8444-555555555555");
        await PullKit.LinkAsync(app, connection, notShared, "acct-view-3", state: BankLinkState.NoLongerShared);
        await PullKit.LinkAsync(app, stale, otherKeys, "acct-view-4");

        var first = await AccountAsync(app.Client(), notShared);
        var second = await AccountAsync(app.Client(), otherKeys);

        Assert.True(first.GetProperty("bankFeedStopped").GetBoolean());
        Assert.Equal(("noLongerShared", "This account is no longer shared."), (first.GetProperty("bankFeed").Str("state"), first.GetProperty("bankFeed").Str("words")));
        Assert.True(second.GetProperty("bankFeedStopped").GetBoolean());
        Assert.Equal("reconnectNeeded", second.GetProperty("bankFeed").Str("state"));
        Assert.True((await AccountAsync(await MemberAsync(app), notShared)).GetProperty("bankFeedStopped").GetBoolean());
    }
}
