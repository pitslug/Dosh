using System.Net;
using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Valuations;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Valuations;

/// <summary>
/// One valuation a day (docs/SPEC.md 4.29) under two adds at once. Each add checks and saves in a serialisable transaction,
/// and the test host's sqlite shares one connection, so the race runs on Postgres only (CI).
/// </summary>
public class ValuationRaceTests
{
    [PostgresFact]
    public async Task Two_adds_on_one_day_at_once_leave_one_valuation_and_answer_the_other_valuation_date_taken()
    {
        var race = new RaceBeforeSave();
        using var host = new TestHost();
        host.Interceptors.Add(race);
        var api = new TestApi(host.CreateClient());
        var house = await api.CreateAccount(BudgetKit.Name("Raced house"), group: "tracking", trackingKind: "property",
            openingCents: 50_000_000, asAt: "2026-06-01");
        HttpResponseMessage? raced = null;
        race.When = db => db.ChangeTracker.Entries<Valuation>().Any(e => e.State == EntityState.Added && e.Entity.AmountCents == 51_000_000);
        race.Race = async () => raced = await api.Post($"/api/accounts/{house}/valuations", new { date = "2026-11-15", amountCents = 52_000_000 });

        var first = await api.Post($"/api/accounts/{house}/valuations", new { date = "2026-11-15", amountCents = 51_000_000 });

        Assert.True(race.Ran);
        var answers = new[] { first, raced! };
        Assert.Single(answers, r => r.StatusCode == HttpStatusCode.OK);
        var refused = Assert.Single(answers, r => r.StatusCode == HttpStatusCode.Conflict);
        var body = System.Text.Json.JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(ValuationService.DateTakenCode, body.GetProperty("code").GetString());
        Assert.Equal("There is already a valuation on 15 Nov 2026. Edit that one instead.", body.GetProperty("detail").GetString());
        var count = 0;
        await host.WithDbAsync(async db => count = await db.Set<Valuation>().CountAsync(v => v.AccountId == house && v.Date == new DateOnly(2026, 11, 15)));
        Assert.Equal(1, count);
    }

    [PostgresFact]
    public async Task Two_deletes_at_once_of_an_accounts_last_two_valuations_leave_one()
    {
        // Security review of 21 December 2026: the delete's "not the only one" check and its save are one serialisable transaction.
        var race = new RaceBeforeSave();
        using var host = new TestHost();
        host.Interceptors.Add(race);
        var api = new TestApi(host.CreateClient());
        var house = await api.CreateAccount(BudgetKit.Name("Raced delete house"), group: "tracking", trackingKind: "property",
            openingCents: 50_000_000, asAt: "2026-06-01");
        var later = (await api.Ok(api.Post($"/api/accounts/{house}/valuations", new { date = "2026-11-15", amountCents = 51_000_000 }))).Id();
        Guid first = default;
        await host.WithDbAsync(async db => first = (await db.Set<Valuation>().SingleAsync(v => v.AccountId == house && v.Id != later)).Id);
        HttpResponseMessage? raced = null;
        race.When = db => db.ChangeTracker.Entries<Valuation>().Any(e => e.State == EntityState.Deleted && e.Entity.Id == first);
        race.Race = async () => raced = await api.Delete($"/api/valuations/{later}");

        var deleted = await api.Delete($"/api/valuations/{first}");

        Assert.True(race.Ran);
        Assert.Single(new[] { deleted, raced! }, r => r.StatusCode == HttpStatusCode.NoContent);
        Assert.Single(new[] { deleted, raced! }, r => r.StatusCode == HttpStatusCode.Conflict);
        var count = 0;
        await host.WithDbAsync(async db => count = await db.Set<Valuation>().CountAsync(v => v.AccountId == house));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task A_valuation_delete_checks_and_saves_in_one_serialisable_transaction()
    {
        var levels = new BankFeed.TransactionLevels();
        using var app = new Budget.FixedDateApp("2026-12-10", levels);
        var house = await app.Api.CreateAccount("House", group: "tracking", trackingKind: "property", openingCents: 50_000_000, asAt: "2026-06-01");
        var later = (await app.Api.Ok(app.Api.Post($"/api/accounts/{house}/valuations", new { date = "2026-11-15", amountCents = 51_000_000 }))).Id();
        levels.Clear();

        Assert.Equal(HttpStatusCode.NoContent, (await app.Api.Delete($"/api/valuations/{later}")).StatusCode);

        Assert.Equal([System.Data.IsolationLevel.Serializable], levels.Seen);
    }
}
