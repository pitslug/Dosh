using System.Net;

namespace Budgeting.Api.Tests.Valuations;

public class ValuationsTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private Task<Guid> Tracking(string name, long openingCents = 60000000) =>
        _api.CreateAccount(name, group: "tracking", trackingKind: "property", openingCents: openingCents, asAt: "2026-06-01");

    [Fact]
    public async Task Valuations_are_listed_newest_first_and_the_latest_is_the_balance()
    {
        var house = await Tracking("Valued House");

        var added = await _api.Ok(_api.Post($"/api/accounts/{house}/valuations", new { date = "2026-11-20", amountCents = 67000000 }));
        await _api.Ok(_api.Post($"/api/accounts/{house}/valuations", new { date = "2026-09-01", amountCents = 63000000 }));

        Assert.Equal("2026-11-20", added.Str("date"));
        Assert.Equal(67000000, added.Cents("amountCents"));
        var list = await _api.Get($"/api/accounts/{house}/valuations");
        Assert.Equal(["2026-11-20", "2026-09-01", "2026-06-01"], list.GetProperty("valuations").EnumerateArray().Select(v => v.Str("date")));
        Assert.Equal(67000000, (await _api.Account(house)).Cents("balanceCents"));
    }

    [Fact]
    public async Task A_valuation_can_be_deleted_but_never_the_last_one()
    {
        var super = await Tracking("Valued Super");
        var later = await _api.Ok(_api.Post($"/api/accounts/{super}/valuations", new { date = "2026-11-01", amountCents = 61000000 }));

        Assert.Equal(HttpStatusCode.NoContent, (await _api.Delete($"/api/valuations/{later.Id()}")).StatusCode);

        var only = Assert.Single((await _api.Get($"/api/accounts/{super}/valuations")).GetProperty("valuations").EnumerateArray());
        await TestApi.Problem(await _api.Delete($"/api/valuations/{only.Id()}"), HttpStatusCode.Conflict);
        await TestApi.Problem(await _api.Delete($"/api/valuations/{Guid.NewGuid()}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Only_tracking_accounts_hold_valuations()
    {
        var cash = await _api.CreateAccount("Valuation Cash");
        await TestApi.Problem(await _api.GetResponse($"/api/accounts/{cash}/valuations"), HttpStatusCode.Conflict);
        await TestApi.Problem(await _api.Post($"/api/accounts/{cash}/valuations", new { date = "2026-11-01", amountCents = 1 }), HttpStatusCode.Conflict);
        await TestApi.Problem(await _api.GetResponse($"/api/accounts/{Guid.NewGuid()}/valuations"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Tracking_account_closes_at_any_value()
    {
        var shares = await Tracking("Sold Shares", openingCents: 1250000);
        var closed = await _api.Ok(_api.Post($"/api/accounts/{shares}/close", null));
        Assert.True(closed.GetProperty("isClosed").GetBoolean());
    }
}
