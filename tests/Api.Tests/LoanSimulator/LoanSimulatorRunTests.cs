using System.Net;
using System.Text.Json.Nodes;
using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Microsoft.EntityFrameworkCore;
using Budgeting.Api.Tests.Budgets;
using static Budgeting.Api.Tests.LoanSimulator.LoanSimKit;

namespace Budgeting.Api.Tests.LoanSimulator;

/// <summary>
/// <c>POST /loan-simulator/run</c> (docs/SPEC.md 4.27, "What a run answers"): the inputs in, every figure out, nothing written,
/// and every refusal a 400 <c>simulation_invalid</c> in the engine's words.
/// </summary>
public class LoanSimulatorRunTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    [Fact]
    public async Task A_run_answers_every_figure_in_the_specs_names()
    {
        var answer = await _api.Ok(Run(_api, Small()));

        var term = answer.GetProperty("term");
        Assert.Equal(300, term.GetProperty("periods").GetInt32());
        Assert.Equal("2051-12-10", term.Str("endDate"));
        Assert.True(term.Cents("minimumCents") > 0);
        foreach (var field in new[] { "paidOff", "paidOffIn", "effectivelyPaidOff", "minimumPaidOff", "cleared", "timeSaved", "totalInterestCents",
                     "minimumTotalInterestCents", "interestSavedCents", "repaymentNowCents", "minimumNowCents", "aboveMinimumCents" })
            Assert.True(answer.GetProperty("tiles").TryGetProperty(field, out _), field);
        var point = answer.GetProperty("series").GetProperty("strategy")[0];
        foreach (var field in new[] { "date", "balanceCents", "offsetCents", "netOwingCents", "interestToDateCents", "paidToDateCents", "propertyCents",
                     "splitCents", "portfolioCents", "lvrBp" })
            Assert.True(point.TryGetProperty(field, out _), field);
        Assert.True(answer.GetProperty("series").TryGetProperty("minimum", out _));
        foreach (var field in new[] { "effectivelyPaidOff", "paidOff", "below75", "below50", "below25", "offsetHalf", "totalRepaidCents", "interestShareBp" })
            Assert.True(answer.GetProperty("milestones").TryGetProperty(field, out _), field);
        var year = answer.GetProperty("years")[0];
        Assert.Equal(2027, year.GetProperty("fy").GetInt32());
        foreach (var field in new[] { "repaidCents", "interestCents", "principalCents", "closingCents", "offsetCents", "netOwingCents", "propertyCents",
                     "lvrBp", "splitCents", "portfolioCents" })
            Assert.True(year.TryGetProperty(field, out _), field);
        Assert.Equal(JsonValueKindNull, answer.GetProperty("property").ValueKind);
        Assert.Equal(JsonValueKindNull, answer.GetProperty("headroom").ValueKind);
        Assert.Equal(JsonValueKindNull, answer.GetProperty("recycling").ValueKind);
        Assert.Equal(0, answer.GetProperty("ignored").GetArrayLength());
    }

    private const System.Text.Json.JsonValueKind JsonValueKindNull = System.Text.Json.JsonValueKind.Null;

    [Fact]
    public async Task A_dated_input_on_or_before_the_start_is_listed_as_ignored_not_refused()
    {
        var body = Small().With("lumpSums", new JsonArray(new JsonObject { ["date"] = "2026-07-15", ["cents"] = 100_000 }));

        var ignored = (await _api.Ok(Run(_api, body))).GetProperty("ignored");

        Assert.Equal(("lumpSum", "2026-07-15"), (ignored[0].Str("kind"), ignored[0].Str("date")));
    }

    [Fact]
    public async Task The_engines_refusal_is_a_400_simulation_invalid_in_its_words()
    {
        Assert.Equal("The interest rate must be between 0% and 100%.", await Invalid(await Run(_api, Small().With("rateBasisPoints", 10_001))));
        Assert.Equal("The balance owing must be more than $0.00.", await Invalid(await Run(_api, Small().With("balanceCents", 0))));
        Assert.Equal("Enter the remaining term or the minimum repayment, not both.",
            await Invalid(await Run(_api, Small().With("minimumCents", 200_000))));
        Assert.Equal("Enter the remaining term or the minimum repayment.", await Invalid(await Run(_api, Small().Without("termMonths"))));
        Assert.Equal("Two rate changes are on 1 Mar 2027.", await Invalid(await Run(_api, Small().With("rateChanges", new JsonArray(
            new JsonObject { ["date"] = "2027-03-01", ["rateBasisPoints"] = 450, ["fromLoan"] = false },
            new JsonObject { ["date"] = "2027-03-01", ["rateBasisPoints"] = 460, ["fromLoan"] = true })))));
    }

    [Fact]
    public async Task Figures_growing_too_large_are_a_400_simulation_invalid_never_a_500()
    {
        var body = Small().With("advanced", true).With("property", new JsonObject { ["valueCents"] = 1_000_000_000_000, ["growthBp"] = 2000 })
            .With("termMonths", 600).With("balanceCents", 1_000_000).With("rateBasisPoints", 600);

        Assert.Equal("These figures grow too large to project.", await Invalid(await Run(_api, body)));
    }

    [Fact]
    public async Task A_box_left_empty_that_has_no_value_of_its_own_is_refused_naming_the_box()
    {
        Assert.Equal("Enter the interest rate.", await Invalid(await Run(_api, Small().With("rateBasisPoints", null))));
        Assert.Equal("Enter the interest rate.", await Invalid(await Run(_api, Small().Without("rateBasisPoints"))));
        Assert.Equal("How often must be weekly, fortnightly or monthly.", await Invalid(await Run(_api, Small().Without("frequency"))));
        Assert.Equal("Enter the start date.", await Invalid(await Run(_api, Small().With("startDate", null))));
        // An empty amount counts as nothing, which the engine then refuses in its own words.
        Assert.Equal("The balance owing must be more than $0.00.", await Invalid(await Run(_api, Small().Without("balanceCents"))));
        Assert.Equal("Enter a date for each lump sum.", await Invalid(await Run(_api, Small().With("lumpSums",
            new JsonArray(new JsonObject { ["date"] = null, ["cents"] = 100 })))));
        Assert.Equal("A lump sum must be more than $0.00.", await Invalid(await Run(_api, Small().With("lumpSums",
            new JsonArray(new JsonObject { ["date"] = "2027-01-01" })))));
        Assert.Equal("Enter a date for each rate change.", await Invalid(await Run(_api, Small().With("rateChanges",
            new JsonArray(new JsonObject { ["rateBasisPoints"] = 450 })))));
        Assert.Equal("Enter the rate for each rate change.", await Invalid(await Run(_api, Small().With("rateChanges",
            new JsonArray(new JsonObject { ["date"] = "2027-01-01" })))));
    }

    [Fact]
    public async Task Advanced_boxes_left_empty_are_refused_only_while_Advanced_is_on()
    {
        var bonus = Small().With("bonus", new JsonObject { ["cents"] = 100_000, ["growthBp"] = 0, ["to"] = "loan" })
            .With("redraws", new JsonArray(new JsonObject { ["cents"] = 100 }))
            .With("property", new JsonObject { ["growthBp"] = 400 })
            .With("recycling", new JsonObject { ["on"] = true });

        // Simple: kept, shown nowhere, left out of every figure and every refusal.
        await _api.Ok(Run(_api, bonus));
        Assert.Equal("Enter the date the bonus is first paid.", await Invalid(await Run(_api, bonus.With("advanced", true))));
        var dated = bonus.With("advanced", true).With("bonus", new JsonObject { ["cents"] = 100_000, ["firstDate"] = "2027-06-30" });
        Assert.Equal("Choose where the bonus goes: the loan or the offset account.", await Invalid(await Run(_api, dated)));
        var placed = dated.With("bonus", new JsonObject { ["cents"] = 100_000, ["firstDate"] = "2027-06-30", ["to"] = "offset" });
        Assert.Equal("Enter a date for each redraw.", await Invalid(await Run(_api, placed)));
        var redrawn = placed.With("redraws", new JsonArray(new JsonObject { ["date"] = "2028-01-01", ["cents"] = 100 }));
        Assert.Equal("The property value must be more than $0.00.", await Invalid(await Run(_api, redrawn)));
        Assert.Equal("Debt recycling needs a property value.", await Invalid(await Run(_api, redrawn.Without("property"))));
        var valued = redrawn.With("property", new JsonObject { ["valueCents"] = 60_000_000 });
        await _api.Ok(Run(_api, valued));
    }

    [Fact]
    public async Task A_body_that_will_not_read_gets_the_bind_refusal()
    {
        var response = await Run(_api, Small().With("frequency", 2));

        Assert.Equal(RequestLog.UnreadableDetail, await Refusal(response, HttpStatusCode.BadRequest, null));
        Assert.Equal(RequestLog.UnreadableDetail,
            await Refusal(await _api.Send(HttpMethod.Post, "/api/loan-simulator/run", "{\"balanceCents\": \"lots\"}"), HttpStatusCode.BadRequest, null));
    }

    [Fact]
    public async Task A_run_writes_nothing()
    {
        var api = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, "Run writes nothing"));
        await api.CreateAccount("Run loan", group: "loan", openingCents: -10_000_000, loan: new
        {
            rateBasisPoints = 500, repaymentCents = 80_000, frequency = "monthly", nextDue = "2026-12-21",
        });
        var before = await CountAsync(api.BudgetId);
        Assert.True(before > 0);

        await api.Ok(Run(api, Example(advanced: true)));
        await api.Ok(Run(api, Example()));
        await Invalid(await Run(api, Small().With("rateBasisPoints", 10_001)));

        Assert.Equal(before, await CountAsync(api.BudgetId));
    }

    [Fact]
    public async Task Every_list_holds_at_most_fifty_entries_even_one_Simple_does_not_count()
    {
        static JsonArray Entries(int count, Func<int, JsonObject> entry) => new(Enumerable.Range(1, count).Select(i => (JsonNode)entry(i)).ToArray());
        var redraws = Entries(51, i => new JsonObject { ["date"] = new DateOnly(2027, 1, 1).AddDays(i).ToString("yyyy-MM-dd"), ["cents"] = 100 });

        Assert.Equal("Enter at most 50 redraws.", await Invalid(await Run(_api, Small().With("redraws", redraws))));
        Assert.Equal("Enter at most 50 lump sums.", await Invalid(await Run(_api, Small().With("lumpSums", redraws.DeepClone()))));
        await _api.Ok(Run(_api, Small().With("redraws", Entries(50, i => new JsonObject()))));
    }

    /// <summary>Every row of every budget-data table in one budget, read past the filter.</summary>
    private async Task<long> CountAsync(Guid budgetId)
    {
        long count = 0;
        await host.WithDbAsync(async db =>
        {
            foreach (var type in db.Model.GetEntityTypes().Where(e => typeof(IBudgetOwned).IsAssignableFrom(e.ClrType)).Select(e => e.ClrType))
                count += await (Task<int>)typeof(LoanSimulatorRunTests).GetMethod(nameof(CountOf), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                    .MakeGenericMethod(type).Invoke(null, [db, budgetId])!;
        }, budgetId);
        return count;
    }

    private static Task<int> CountOf<T>(AppDbContext db, Guid budgetId) where T : class, IBudgetOwned =>
        db.Set<T>().IgnoreQueryFilters().CountAsync(e => e.BudgetId == budgetId);
}
