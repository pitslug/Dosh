using System.Data;
using System.Net;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Fund underfunded hands out Unallocated and never takes it below zero (docs/SPEC.md 4.6). Two presses at once read the
/// same Unallocated, so only the serialisable transaction stops both handing it out: the second press is interleaved by
/// hand inside the first, after the first has read and before it saves. The race needs Postgres (the sqlite test host
/// shares one connection), so these run in CI only; what they rest on, that the write asks for a serialisable transaction,
/// is shown on any database. All names and figures are invented.
/// </summary>
public class FundUnderfundedRaceTests
{
    private const string Month = "2026-12";

    /// <summary>500.00 to hand out, and two categories each 500.00 short.</summary>
    private static async Task<(Guid Rent, Guid Power)> ShortAsync(FixedDateApp app)
    {
        await app.Api.CreateAccount("Everyday", openingCents: 50_000, asAt: "2026-12-01");
        var rent = await app.Category("Rent");
        var power = await app.Category("Power");
        await app.SetNeed(rent, "monthly", 50_000);
        await app.SetNeed(power, "monthly", 50_000);
        return (rent, power);
    }

    private static Task<HttpResponseMessage> Fund(FixedDateApp app, Guid categoryId) =>
        app.Api.Post($"/api/budget/{Month}/fund-underfunded", new { categoryIds = new[] { categoryId } });

    [Fact]
    public async Task Fund_underfunded_asks_for_a_serialisable_transaction()
    {
        var levels = new TransactionLevels();
        using var app = new FixedDateApp("2026-12-10", levels);
        var (rent, _) = await ShortAsync(app);
        levels.Clear();

        await app.Api.Ok(Fund(app, rent));

        Assert.Equal([IsolationLevel.Serializable], levels.Seen);
    }

    [PostgresFact]
    public async Task Two_presses_for_different_categories_at_once_hand_out_Unallocated_once_and_one_answers_409()
    {
        var race = new RaceBeforeSave();
        var levels = new TransactionLevels();
        using var app = new FixedDateApp("2026-12-10", race, levels);
        var (rent, power) = await ShortAsync(app);
        HttpStatusCode? raced = null;
        race.When = db => db.ChangeTracker.Entries<Allocation>().Any(e => e.Entity.CategoryId == rent && e.State == EntityState.Added);
        race.Race = async () => raced = (await Fund(app, power)).StatusCode;
        levels.Clear();

        var first = await Fund(app, rent);

        Assert.True(race.Ran);
        // What the outcome rests on: both presses ran in serialisable transactions.
        Assert.Equal([IsolationLevel.Serializable, IsolationLevel.Serializable], levels.Seen);
        Assert.Equal(HttpStatusCode.OK, raced);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        var month = await app.Month(Month);
        Assert.Equal(0, month.Cents("unallocatedCents"));
        Assert.Equal((0L, 50_000L), (month.Figures(rent).Cents("allocatedCents"), month.Figures(power).Cents("allocatedCents")));
    }

    [PostgresFact]
    public async Task Two_presses_for_the_same_category_at_once_fund_it_once()
    {
        var race = new RaceBeforeSave();
        using var app = new FixedDateApp("2026-12-10", race);
        var (rent, _) = await ShortAsync(app);
        HttpStatusCode? raced = null;
        race.When = db => db.ChangeTracker.Entries<Allocation>().Any(e => e.Entity.CategoryId == rent && e.State == EntityState.Added);
        race.Race = async () => raced = (await Fund(app, rent)).StatusCode;

        var first = await Fund(app, rent);

        Assert.True(race.Ran);
        Assert.Equal(HttpStatusCode.OK, raced);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        var month = await app.Month(Month);
        Assert.Equal((0L, 50_000L), (month.Cents("unallocatedCents"), month.Figures(rent).Cents("allocatedCents")));
    }
}
