using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Budgets;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.LoanSimulator.LoanSimKit;

namespace Budgeting.Api.Tests.LoanSimulator;

/// <summary>
/// Property from a tracking account (docs/SPEC.md 4.27): <c>property.accountId</c> names an open property tracking account in
/// this budget, checked only while Advanced is on, kept in a scenario, read as null once it no longer is one, and never read by
/// the run. All figures are invented.
/// </summary>
public class LoanSimulatorPropertyAccountTests(TestHost host) : IClassFixture<TestHost>
{
    private const string Words = "Choose a property tracking account.";

    private readonly TestApi _api = new(host.CreateClient());

    private Task<Guid> Tracking(TestApi api, string stem, string kind = "property") =>
        api.CreateAccount(BudgetKit.Name(stem), group: "tracking", trackingKind: kind, openingCents: 90_000_000, asAt: "2026-06-01");

    private static JsonObject WithProperty(Guid? accountId, bool advanced = true) =>
        Example(advanced).With("property", new JsonObject
        {
            ["valueCents"] = 110_000_000, ["growthBp"] = 400, ["accountId"] = accountId?.ToString(),
        });

    private static JsonObject Scenario(string name, JsonObject inputs) => new() { ["name"] = name, ["inputs"] = inputs };

    [Fact]
    public async Task A_run_takes_an_open_property_tracking_account_and_answers_as_it_would_without_one()
    {
        var house = await Tracking(_api, "Sim house");

        var linked = await _api.Ok(Run(_api, WithProperty(house)));
        var typed = await _api.Ok(Run(_api, WithProperty(null)));

        Assert.Equal(typed.GetRawText(), linked.GetRawText());
    }

    [Fact]
    public async Task Anything_but_an_open_property_tracking_account_in_this_budget_is_refused_alike()
    {
        var cash = await _api.CreateAccount(BudgetKit.Name("Sim cash"));
        var super = await Tracking(_api, "Sim super", "super");
        var sold = await Tracking(_api, "Sim sold house");
        await _api.Ok(_api.Post($"/api/accounts/{sold}/close", null));
        var other = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, "Sim elsewhere"));
        var theirs = await Tracking(other, "Their house");

        foreach (var id in new[] { cash, super, sold, theirs, Guid.NewGuid() })
            Assert.Equal(Words, await Invalid(await Run(_api, WithProperty(id))));
    }

    [Fact]
    public async Task In_Simple_the_account_is_not_checked_and_is_stored_as_null()
    {
        var cash = await _api.CreateAccount(BudgetKit.Name("Sim simple cash"));
        var house = await Tracking(_api, "Sim simple house");

        await _api.Ok(Run(_api, WithProperty(cash, advanced: false)));
        foreach (var account in new[] { cash, house })
        {
            var saved = await _api.Ok(Send(_api, HttpMethod.Post, "/api/loan-scenarios", Scenario(BudgetKit.Name("Simple kept"), WithProperty(account, advanced: false))));
            Assert.Equal(JsonValueKind.Null, saved.GetProperty("inputs").GetProperty("property").GetProperty("accountId").ValueKind);
            string? stored = null;
            await host.WithDbAsync(async db => stored = (await db.Set<Budgeting.Api.LoanSimulator.LoanScenario>().SingleAsync(x => x.Id == saved.Id())).Inputs);
            Assert.DoesNotContain(account.ToString(), stored);
            // The figures are kept as sent.
            Assert.Equal(110_000_000, saved.GetProperty("inputs").GetProperty("property").Cents("valueCents"));
        }
    }

    [Fact]
    public async Task A_scenario_keeps_the_account_and_a_save_refuses_one_that_is_not_a_property_tracking_account()
    {
        var house = await Tracking(_api, "Kept house");
        var cash = await _api.CreateAccount(BudgetKit.Name("Kept cash"));
        var name = BudgetKit.Name("Linked property");

        var saved = await _api.Ok(Send(_api, HttpMethod.Post, "/api/loan-scenarios", Scenario(name, WithProperty(house))));
        Assert.Equal(house.ToString(), saved.GetProperty("inputs").GetProperty("property").Str("accountId"));
        var opened = await _api.Get($"/api/loan-scenarios/{saved.Id()}");
        Assert.Equal(house.ToString(), opened.GetProperty("inputs").GetProperty("property").Str("accountId"));

        var refusedName = BudgetKit.Name("Linked to cash");
        Assert.Equal(Words, await Invalid(await Send(_api, HttpMethod.Post, "/api/loan-scenarios", Scenario(refusedName, WithProperty(cash)))));
        Assert.DoesNotContain(refusedName, (await _api.Get("/api/loan-scenarios")).GetRawText());

        var replace = new JsonObject { ["name"] = name, ["revision"] = 0, ["inputs"] = WithProperty(cash) };
        Assert.Equal(Words, await Invalid(await Send(_api, HttpMethod.Put, $"/api/loan-scenarios/{saved.Id()}", replace)));
        Assert.Equal(0, (await _api.Get($"/api/loan-scenarios/{saved.Id()}")).GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task A_stored_account_that_is_no_longer_an_open_property_tracking_account_reads_null_and_the_figures_stay()
    {
        var closed = await Tracking(_api, "Closed house");
        var changed = await Tracking(_api, "Now super");
        var stays = await Tracking(_api, "Still a house");
        var ids = new List<Guid>();
        foreach (var account in new[] { closed, changed, stays })
            ids.Add((await _api.Ok(Send(_api, HttpMethod.Post, "/api/loan-scenarios", Scenario(BudgetKit.Name("Property read"), WithProperty(account))))).Id());

        await _api.Ok(_api.Post($"/api/accounts/{closed}/close", null));
        await host.WithDbAsync(async db =>
        {
            (await db.Set<Account>().SingleAsync(a => a.Id == changed)).TrackingKind = TrackingKind.Super;
            await db.SaveChangesAsync();
        });

        for (var i = 0; i < 2; i++)
        {
            var property = (await _api.Get($"/api/loan-scenarios/{ids[i]}")).GetProperty("inputs").GetProperty("property");
            Assert.Equal(JsonValueKind.Null, property.GetProperty("accountId").ValueKind);
            Assert.Equal((110_000_000, 400), (property.Cents("valueCents"), property.GetProperty("growthBp").GetInt32()));
        }
        Assert.Equal(stays.ToString(),
            (await _api.Get($"/api/loan-scenarios/{ids[2]}")).GetProperty("inputs").GetProperty("property").Str("accountId"));
    }
}
