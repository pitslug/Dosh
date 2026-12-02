using System.Net;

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
        var week = await app.Month("2026-12", "?scale=week");

        Assert.Equal(86667, month.Figures(rent).Cents("planCents"));
        Assert.Equal(20000, week.Figures(rent).Cents("planCents"));
        Assert.Equal(20000, week.Figures(rent).Cents("neededCents"));
        Assert.Equal(80000, week.Figures(rent).Cents("monthNeededCents"));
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
        Assert.Equal("kind is required: weekly, fortnightly or monthly.", detail);
    }
}
