using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Accounts;
using Budgeting.Api.Logging;
using Microsoft.EntityFrameworkCore;
using Budgeting.Api.Tests.Budgets;
using static Budgeting.Api.Tests.LoanSimulator.LoanSimKit;
using Scenario = Budgeting.Api.LoanSimulator.LoanScenario;

namespace Budgeting.Api.Tests.LoanSimulator;

/// <summary>
/// Saved scenarios (docs/SPEC.md 4.27, "Scenarios"): budget data under <c>/loan-scenarios</c>, kept with the budget, checked as
/// a run checks them, one name per budget with case ignored, written with the revision read.
/// </summary>
public class LoanScenarioTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static JsonObject Body(string name, Guid? accountId = null, JsonObject? inputs = null) => new()
    {
        ["name"] = name, ["accountId"] = accountId?.ToString(), ["inputs"] = inputs ?? Small(),
    };

    private static JsonObject Replace(string name, int revision, JsonObject? inputs = null) => new()
    {
        ["name"] = name, ["revision"] = revision, ["inputs"] = inputs ?? Small(),
    };

    private async Task<Guid> LoanAsync(TestApi api, string stem = "Scenario loan") =>
        await api.CreateAccount(BudgetKit.Name(stem), group: "loan", openingCents: -10_000_000, loan: new
        {
            rateBasisPoints = 500, repaymentCents = 80_000, frequency = "monthly", nextDue = "2026-12-21",
        });

    private Task<HttpResponseMessage> Post(TestApi api, JsonObject body) => Send(api, HttpMethod.Post, "/api/loan-scenarios", body);

    private Task<HttpResponseMessage> Put(TestApi api, Guid id, JsonObject body) => Send(api, HttpMethod.Put, $"/api/loan-scenarios/{id}", body);

    [Fact]
    public async Task A_scenario_is_saved_listed_opened_replaced_and_deleted()
    {
        var loan = await LoanAsync(_api, "Mortgage loan");
        var loanName = (await _api.Account(loan)).Str("name");
        var name = BudgetKit.Name("Mortgage");

        var saved = await _api.Ok(Post(_api, Body(name, loan, Example())));
        var id = saved.Id();
        Assert.Equal((name, loan.ToString(), 0), (saved.Str("name"), saved.Str("accountId"), saved.GetProperty("revision").GetInt32()));
        Assert.True(JsonNode.DeepEquals(Example(), JsonNode.Parse(saved.GetProperty("inputs").GetRawText())), saved.GetProperty("inputs").GetRawText());

        var listed = Assert.Single((await _api.Get("/api/loan-scenarios")).EnumerateArray(), s => s.Id() == id);
        Assert.Equal<(string?, string?, string?)>((name, loan.ToString(), loanName), (listed.Str("name"), listed.Str("accountId"), listed.Str("accountName")));
        Assert.True(listed.TryGetProperty("updatedAt", out _));

        var opened = await _api.Get($"/api/loan-scenarios/{id}");
        Assert.Equal(["id", "name", "accountId", "revision", "inputs"], opened.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.True(JsonNode.DeepEquals(Example(), JsonNode.Parse(opened.GetProperty("inputs").GetRawText())));

        var renamed = BudgetKit.Name("Mortgage two");
        var replaced = await _api.Ok(Put(_api, id, Replace(renamed, 0, Example(advanced: true))));
        Assert.Equal((renamed, 1, true), (replaced.Str("name"), replaced.GetProperty("revision").GetInt32(),
            replaced.GetProperty("inputs").GetProperty("advanced").GetBoolean()));
        // A loan the scenario started from stays with it.
        Assert.Equal(loan.ToString(), replaced.Str("accountId"));

        Assert.Equal(HttpStatusCode.NoContent, (await _api.Delete($"/api/loan-scenarios/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.GetResponse($"/api/loan-scenarios/{id}")).StatusCode);
    }

    [Fact]
    public async Task A_scenario_of_figures_typed_in_has_no_account()
    {
        var saved = await _api.Ok(Post(_api, Body(BudgetKit.Name("Typed"))));

        Assert.Equal(JsonValueKind.Null, saved.GetProperty("accountId").ValueKind);
        var listed = Assert.Single((await _api.Get("/api/loan-scenarios")).EnumerateArray(), s => s.Id() == saved.Id());
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("accountName").ValueKind);
    }

    [Fact]
    public async Task The_list_is_ordered_by_name_with_case_ignored()
    {
        var api = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, "Scenario order"));
        foreach (var name in new[] { "beta", "Alpha", "Gamma" }) await api.Ok(Post(api, Body(name)));

        var names = (await api.Get("/api/loan-scenarios")).EnumerateArray().Select(s => s.Str("name")).ToArray();

        Assert.Equal(["Alpha", "beta", "Gamma"], names.AsEnumerable());
    }

    [Fact]
    public async Task A_name_already_used_with_any_case_is_409_scenario_name_taken()
    {
        var name = BudgetKit.Name("Holiday house");
        var first = (await _api.Ok(Post(_api, Body(name)))).Id();
        var other = (await _api.Ok(Post(_api, Body(BudgetKit.Name("Investment"))))).Id();

        var again = await Post(_api, Body(name.ToUpperInvariant()));
        Assert.Equal($"There is already a scenario called {name.ToUpperInvariant()}.", await Refusal(again, HttpStatusCode.Conflict, "scenario_name_taken"));
        var renamed = await Put(_api, other, Replace("  " + name.ToLowerInvariant() + " ", 0));
        Assert.Equal($"There is already a scenario called {name.ToLowerInvariant()}.", await Refusal(renamed, HttpStatusCode.Conflict, "scenario_name_taken"));

        // Its own name in another case is no clash.
        await _api.Ok(Put(_api, first, Replace(name.ToUpperInvariant(), 0)));
    }

    [Fact]
    public async Task A_stale_revision_is_409_scenario_changed_and_changes_nothing()
    {
        var name = BudgetKit.Name("Refinance");
        var id = (await _api.Ok(Post(_api, Body(name)))).Id();
        await _api.Ok(Put(_api, id, Replace(name, 0, Small().With("rateBasisPoints", 450))));

        var stale = await Put(_api, id, Replace(name, 0, Small().With("rateBasisPoints", 400)));
        var unchangedButStale = await Put(_api, id, Replace(name, 0, Small().With("rateBasisPoints", 450)));

        const string words = "This scenario was changed elsewhere. Open it again, or save yours as a new scenario.";
        Assert.Equal(words, await Refusal(stale, HttpStatusCode.Conflict, "scenario_changed"));
        Assert.Equal(words, await Refusal(unchangedButStale, HttpStatusCode.Conflict, "scenario_changed"));
        var opened = await _api.Get($"/api/loan-scenarios/{id}");
        Assert.Equal((1, 450), (opened.GetProperty("revision").GetInt32(), opened.GetProperty("inputs").GetProperty("rateBasisPoints").GetInt32()));
    }

    [Fact]
    public async Task Inputs_are_checked_as_a_run_checks_them_and_nothing_is_saved()
    {
        var name = BudgetKit.Name("Bad rate");

        Assert.Equal("The interest rate must be between 0% and 100%.",
            await Invalid(await Post(_api, Body(name, inputs: Small().With("rateBasisPoints", 10_001)))));
        Assert.Equal("Enter the interest rate.", await Invalid(await Post(_api, Body(name, inputs: Small().With("rateBasisPoints", null)))));
        Assert.Equal(RequestLog.UnreadableDetail, await Refusal(await _api.Send(HttpMethod.Post, "/api/loan-scenarios",
            "{\"name\":\"" + name + "\",\"inputs\":{\"frequency\":3}}"), HttpStatusCode.BadRequest, null));
        var id = (await _api.Ok(Post(_api, Body(name)))).Id();
        Assert.Equal("These figures grow too large to project.", await Invalid(await Put(_api, id, Replace(name, 0, Small()
            .With("advanced", true).With("property", new JsonObject { ["valueCents"] = 1_000_000_000_000, ["growthBp"] = 2000 })
            .With("termMonths", 600).With("balanceCents", 1_000_000).With("rateBasisPoints", 600)))));
        Assert.Equal(0, (await _api.Get($"/api/loan-scenarios/{id}")).GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task Advanced_inputs_kept_while_Simple_is_on_are_saved_as_they_are_even_unfinished()
    {
        var inputs = Small().With("bonus", new JsonObject { ["cents"] = 50_000, ["firstDate"] = null, ["growthBp"] = 0, ["to"] = null });

        var saved = await _api.Ok(Post(_api, Body(BudgetKit.Name("Unfinished"), inputs: inputs)));

        var bonus = saved.GetProperty("inputs").GetProperty("bonus");
        Assert.Equal((50_000, JsonValueKind.Null), (bonus.Cents("cents"), bonus.GetProperty("firstDate").ValueKind));
    }

    [Fact]
    public async Task A_list_kept_while_Simple_is_on_is_still_held_to_fifty_entries()
    {
        var redraws = new JsonArray(Enumerable.Range(1, 51).Select(i => (JsonNode)new JsonObject { ["cents"] = i }).ToArray());
        var name = BudgetKit.Name("Many redraws");

        Assert.Equal("Enter at most 50 redraws.", await Invalid(await Post(_api, Body(name, inputs: Small().With("redraws", redraws)))));
        Assert.DoesNotContain(name, (await _api.Get("/api/loan-scenarios")).GetRawText());
    }

    [Fact]
    public async Task A_name_must_be_one_to_eighty_characters()
    {
        Assert.Equal("Enter a name for the scenario.", await Refusal(await Post(_api, Body("   ")), HttpStatusCode.BadRequest, null));
        Assert.Equal("A scenario's name can be at most 80 characters.",
            await Refusal(await Post(_api, Body(new string('x', 81))), HttpStatusCode.BadRequest, null));
        await _api.Ok(Post(_api, Body(BudgetKit.Name(new string('y', 60)))));
    }

    [Fact]
    public async Task An_account_that_is_not_a_loan_in_this_budget_is_400_alike_whatever_it_is()
    {
        var cash = await _api.CreateAccount(BudgetKit.Name("Everyday"));
        var other = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, "Scenario elsewhere"));
        var theirs = await LoanAsync(other);

        var answers = new List<string>();
        foreach (var id in new[] { cash, theirs, Guid.NewGuid() })
            answers.Add(await Refusal(await Post(_api, Body(BudgetKit.Name("Wrong account"), id)), HttpStatusCode.BadRequest, null));

        Assert.All(answers, a => Assert.Equal("A scenario starts from a loan in this budget.", a));
    }

    [Fact]
    public async Task A_budget_keeps_at_most_fifty_scenarios()
    {
        var api = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, "Scenario limit"));
        var stored = (await api.Ok(Post(api, Body("First")))).Id();
        string? inputs = null;
        await host.WithDbAsync(async db =>
        {
            inputs = (await db.Set<Scenario>().SingleAsync(s => s.Id == stored)).Inputs;
            for (var i = 2; i <= 50; i++)
                db.Add(new Scenario { Name = $"Stored {i}", NameKey = $"stored {i}", Inputs = inputs, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }, api.BudgetId);

        var refused = await Post(api, Body("One too many"));

        Assert.Equal("A budget keeps at most 50 scenarios.", await Refusal(refused, HttpStatusCode.Conflict, "scenario_limit"));
        Assert.Equal(50, (await api.Get("/api/loan-scenarios")).GetArrayLength());
    }

    [Fact]
    public async Task Stored_inputs_that_no_longer_read_answer_null()
    {
        var garbled = (await _api.Ok(Post(_api, Body(BudgetKit.Name("Garbled"))))).Id();
        var future = (await _api.Ok(Post(_api, Body(BudgetKit.Name("From the future"))))).Id();
        await host.WithDbAsync(async db =>
        {
            (await db.Set<Scenario>().SingleAsync(s => s.Id == garbled)).Inputs = "{ not json";
            (await db.Set<Scenario>().SingleAsync(s => s.Id == future)).Inputs = """{"format":99,"inputs":{"balanceCents":1}}""";
            await db.SaveChangesAsync();
        });

        Assert.Equal(JsonValueKind.Null, (await _api.Get($"/api/loan-scenarios/{garbled}")).GetProperty("inputs").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await _api.Get($"/api/loan-scenarios/{future}")).GetProperty("inputs").ValueKind);
    }

    [Fact]
    public async Task A_scenario_whose_account_is_no_longer_a_loan_reads_with_no_account()
    {
        var loan = await LoanAsync(_api, "Becomes cash");
        var id = (await _api.Ok(Post(_api, Body(BudgetKit.Name("Orphan"), loan)))).Id();
        await host.WithDbAsync(async db =>
        {
            (await db.Set<Account>().SingleAsync(a => a.Id == loan)).Group = AccountGroup.Cash;
            await db.SaveChangesAsync();
        });

        Assert.Equal(JsonValueKind.Null, (await _api.Get($"/api/loan-scenarios/{id}")).GetProperty("accountId").ValueKind);
        var listed = Assert.Single((await _api.Get("/api/loan-scenarios")).EnumerateArray(), s => s.Id() == id);
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (listed.GetProperty("accountId").ValueKind, listed.GetProperty("accountName").ValueKind));
    }

    [Fact]
    public async Task Another_budgets_scenario_answers_exactly_as_one_that_does_not_exist()
    {
        var other = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, "Scenario owner"));
        var theirs = (await other.Ok(Post(other, Body("Theirs")))).Id();
        var unknown = Guid.NewGuid();

        foreach (var (method, body) in new (HttpMethod, JsonObject?)[] { (HttpMethod.Get, null), (HttpMethod.Put, Replace("Mine", 0)), (HttpMethod.Delete, null) })
        {
            Task<HttpResponseMessage> Call(Guid id) => body is null
                ? _api.Client.SendAsync(new HttpRequestMessage(method, _api.Url($"/api/loan-scenarios/{id}")))
                : Send(_api, method, $"/api/loan-scenarios/{id}", body);
            var foreign = await Call(theirs);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            Assert.Equal(await BudgetKit.RefusalAsync(await Call(unknown)), await BudgetKit.RefusalAsync(foreign));
        }
        Assert.DoesNotContain(theirs.ToString(), (await _api.Get("/api/loan-scenarios")).GetRawText());
        Assert.Equal("Theirs", (await other.Get($"/api/loan-scenarios/{theirs}")).Str("name"));
    }
}
