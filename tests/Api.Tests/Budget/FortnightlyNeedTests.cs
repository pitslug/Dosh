using System.Net;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Import;
using Budgeting.Api.Infrastructure;
using Budgeting.Engine.Needs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using NeedRow = Budgeting.Api.Categories.Need;

namespace Budgeting.Api.Tests.Budget;

/// <summary>An amount each fortnight (SPEC 2.2) through the API. All figures are invented.</summary>
public class FortnightlyNeedTests
{
    [Fact]
    public async Task Fortnightly_need_of_400_needs_800_in_December_2026_and_1000_in_January_2027()
    {
        using var app = new FixedDateApp("2026-11-30");
        await app.Api.Ok(app.Api.Put("/api/settings", new { weekCountWeekday = "friday" }));
        var rent = await app.Category("Rent");
        await app.SetNeed(rent, "fortnightly", 40000);

        var december = await app.Month("2026-12");
        var january = await app.Month("2027-01");

        Assert.Equal(80000, december.Figures(rent).Cents("neededCents"));
        Assert.Equal(80000, december.Figures(rent).Cents("monthNeededCents"));
        Assert.Equal(100000, january.Figures(rent).Cents("neededCents"));
        Assert.Equal("fortnightly", december.CategoryIn(rent).GetProperty("need").Str("kind"));

        // The kind round-trips through the category tree.
        var tree = await app.Api.Get("/api/categories");
        var need = tree.EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray()).Single(c => c.Id() == rent).GetProperty("need");
        Assert.Equal("fortnightly", need.Str("kind"));
        Assert.Equal(40000, need.Cents("amountCents"));
        Assert.Equal("topUp", need.Str("mode"));
    }

    [Fact]
    public async Task Plan_figure_of_a_400_fortnightly_need_is_866_67_a_month_and_200_a_week()
    {
        using var app = new FixedDateApp("2026-11-30");
        await app.Api.Ok(app.Api.Put("/api/settings", new { weekCountWeekday = "friday" }));
        var rent = await app.Category("Rent");
        await app.SetNeed(rent, "fortnightly", 40000);

        var month = await app.Month("2026-12", "?scale=month&mode=plan");

        Assert.Equal(86667, month.Figures(rent).Cents("planCents"));
        Assert.Equal(80000, month.Figures(rent).Cents("monthNeededCents"));
        // The week is not a read scale (owner, 21 December 2026): funding the week adds its one Friday's share, 200.00.
        Assert.Equal(20000, (await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = rent, scale = "week" }))).Cents("allocatedCents"));
    }

    [Theory]
    [InlineData("topUp", 70000)]
    [InlineData("setAside", 80000)]
    public async Task Fortnightly_need_tops_up_or_sets_aside_depending_on_its_mode(string mode, long expected)
    {
        // 400.00 a fortnight, December 2026 has four Fridays, 100.00 carried in from November.
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.Ok(app.Api.Put("/api/settings", new { weekCountWeekday = "friday" }));
        await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-11-01");
        var rent = await app.Category("Rent");
        await app.Api.Ok(app.Api.Put($"/api/categories/{rent}/need", new { kind = "fortnightly", amountCents = 40000, mode }));
        await app.Allocate("2026-11", rent, 10000);

        var december = await app.Month("2026-12");
        Assert.Equal(expected, december.Figures(rent).Cents("neededCents"));
        Assert.Equal(expected, december.Figures(rent).Cents("underfundedCents"));
        Assert.Equal(mode, december.CategoryIn(rent).GetProperty("need").Str("mode"));
    }

    [Fact]
    public async Task A_need_without_a_kind_is_refused_naming_every_kind()
    {
        using var app = new FixedDateApp("2026-11-30");
        var rent = await app.Category("Rent");
        var detail = await TestApi.Problem(await app.Api.Put($"/api/categories/{rent}/need", new { amountCents = 100 }), HttpStatusCode.BadRequest);
        Assert.Equal("Choose what this category needs: nothing, an amount each week, fortnight or month, or an amount by a date.", detail);
    }

    [Fact]
    public async Task An_odd_cent_fortnightly_amount_in_a_five_week_month_rounds_the_half_cent_up()
    {
        // 400.01 a fortnight x 5 Fridays in January 2027 / 2 = 1,000.025, so 1,000.03; 0.01 a fortnight is 0.03.
        using var app = new FixedDateApp("2026-12-02");
        await app.Api.Ok(app.Api.Put("/api/settings", new { weekCountWeekday = "friday" }));
        var rent = await app.Category("Rent");
        var tiny = await app.Category("Tiny");
        await app.SetNeed(rent, "fortnightly", 40001);
        await app.SetNeed(tiny, "fortnightly", 1);

        var january = await app.Month("2027-01");
        Assert.Equal(100003, january.Figures(rent).Cents("monthNeededCents"));
        Assert.Equal(3, january.Figures(tiny).Cents("monthNeededCents"));
        Assert.Equal(2, (await app.Month("2026-12")).Figures(tiny).Cents("monthNeededCents"));
    }

    [Fact]
    public async Task Runway_and_funded_ahead_count_half_a_fortnightly_amount_each_week()
    {
        // Monday 30 November 2026, Friday weeks. 200.00 a fortnight falls due as 100.00 a week (December 400.00 over four
        // Fridays, January 500.00 over five); 250.00 set aside covers two whole weeks.
        using var app = new FixedDateApp("2026-11-30");
        await app.Api.Ok(app.Api.Put("/api/settings", new { weekCountWeekday = "friday" }));
        await app.Api.CreateAccount("Everyday", openingCents: 25000, asAt: "2026-11-01");
        var rent = await app.Category("Rent");
        await app.SetNeed(rent, "fortnightly", 20000);
        await app.Allocate("2026-11", rent, 25000);

        var runway = await app.Api.Get("/api/budget/2026-11/runway?scale=week");
        var cells = runway.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("categoryId").GetGuid() == rent)
            .GetProperty("cells").EnumerateArray().ToList();
        Assert.Equal([10000L, 10000, 10000, 10000, 10000, 10000, 10000, 10000], cells.Select(c => c.Cents("neededCents")));
        Assert.Equal([true, true, false, false, false, false, false, false], cells.Select(c => c.GetProperty("funded").GetBoolean()));

        var month = await app.Month("2026-11");
        Assert.Equal(2, month.Figures(rent).GetProperty("fundedWeeks").GetInt32());
        Assert.Equal(2, month.GetProperty("fundedAhead").GetProperty("weeks").GetInt32());
    }

    [Fact]
    public async Task The_need_write_itself_refuses_a_kind_or_mode_outside_the_enum_and_stores_nothing()
    {
        // The JSON options already refuse a number for a choice (EnumWordsTests); the write checks again because the
        // engine's constructors throw on an unknown kind or mode, which would break every budget read.
        using var app = new FixedDateApp("2026-11-30");
        var rent = await app.Category("Rent");
        async Task<string> Refusal(NeedInput input)
        {
            await using var scope = app.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(TestHost.DefaultBudgetId);
            var service = scope.ServiceProvider.GetRequiredService<CategoryNeedService>();
            var problem = await Assert.ThrowsAsync<ApiProblem>(() => service.PutAsync(rent, input));
            Assert.Equal((400, "need_invalid"), (problem.Status, problem.Code));
            return problem.Message;
        }

        Assert.Equal("Choose what this category needs: nothing, an amount each week, fortnight or month, or an amount by a date.", await Refusal(new NeedInput((NeedChoice)7, 100, null, null, null)));
        Assert.Equal("Choose what this category needs: nothing, an amount each week, fortnight or month, or an amount by a date.", await Refusal(new NeedInput((NeedChoice)(-1), 100, NeedMode.TopUp, null, null)));
        Assert.Equal("Choose whether to top up to the amount or set it aside every time.", await Refusal(new NeedInput(NeedChoice.Weekly, 100, (NeedMode)7, null, null)));
        Assert.Equal("Choose whether to top up to the amount or set it aside every time.", await Refusal(new NeedInput(NeedChoice.Fortnightly, 100, (NeedMode)(-1), null, null)));
        Assert.Equal("Choose a priority: critical, important, flexible, savings or criticalSavings.", await Refusal(new NeedInput(NeedChoice.Weekly, 100, null, (CategoryPriority)9, null)));
        Assert.Equal("Choose how often it repeats.",
            await Refusal(new NeedInput(NeedChoice.ByDate, 100, null, null, new NeedByDateInput(null, null, (NeedRepeat)5, null, null, null))));

        await app.WithDbAsync(async db => Assert.Empty(await db.Set<NeedRow>().IgnoreQueryFilters().Where(n => n.CategoryId == rent).ToListAsync()));
        Assert.Equal(0, (await app.Month("2026-12")).Figures(rent).Cents("monthNeededCents"));
    }

    [Theory]
    [InlineData("weekly")]
    [InlineData("fortnightly")]
    [InlineData("monthly")]
    public async Task A_need_amount_beyond_the_largest_the_app_holds_is_refused_and_the_largest_reads_at_every_scale(string kind)
    {
        using var app = new FixedDateApp("2026-11-30");
        var rent = await app.Category("Rent");
        var detail = await TestApi.Problem(await app.Api.Put($"/api/categories/{rent}/need", new { kind, amountCents = ImportPlanner.MaxCents + 1 }), HttpStatusCode.BadRequest);
        Assert.Equal("The amount is larger than the app can hold.", detail);
        await app.WithDbAsync(async db => Assert.Empty(await db.Set<NeedRow>().IgnoreQueryFilters().Where(n => n.CategoryId == rent).ToListAsync()));

        // The largest amount is kept and every scale still reads: the engine's checked sums do not overflow. The budget read
        // is at the month only (owner, 3 and 21 December 2026); the Runway and fund a period still take the others.
        await app.SetNeed(rent, kind, ImportPlanner.MaxCents);
        foreach (var query in new[] { "?scale=month", "?scale=month&mode=plan" })
            Assert.True((await app.Month("2027-01", query)).Figures(rent).Cents("planCents") > 0);
        foreach (var scale in new[] { "week", "fortnight", "month", "year" })
            await app.Api.Get($"/api/budget/2026-11/runway?scale={scale}");
        // Fund a period works the figure out too. January 2027 has five Fridays, so the month asks 5 x, 2.5 x and 1 x the largest
        // amount; the presses run one after another, so each adds what is left of its period. Each press adds exactly its
        // figure, or is refused in words as beyond the largest allocation (null below); never a 500.
        var expected = new Dictionary<string, long?[]>
        {
            // week, fortnight, month
            ["weekly"] = [ImportPlanner.MaxCents, null, null],
            ["fortnightly"] = [ImportPlanner.MaxCents / 2, ImportPlanner.MaxCents / 2, null],
            ["monthly"] = [ImportPlanner.MaxCents / 5, ImportPlanner.MaxCents / 5, ImportPlanner.MaxCents * 3 / 5],
        }[kind];
        var scales = new[] { "week", "fortnight", "month" };
        for (var i = 0; i < scales.Length; i++)
        {
            var response = await app.Api.Post("/api/budget/2027-01/fund-period", new { categoryId = rent, scale = scales[i] });
            if (expected[i] is long add)
                Assert.Equal(add, (await app.Api.Ok(Task.FromResult(response))).Cents("allocatedCents"));
            else
                Assert.Equal("This would take an allocation beyond the largest amount the app can hold.",
                    await TestApi.Problem(response, HttpStatusCode.BadRequest));
        }
    }
}
