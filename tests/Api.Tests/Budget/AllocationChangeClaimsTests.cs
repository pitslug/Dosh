using System.Text.Json;
using Budgeting.Api.Budget;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Undo;
using Budgeting.Engine;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Claims of docs/SPEC.md 4.6 "Changes this month" that <see cref="AllocationChangeTests"/> leaves open: fund a period over a
/// month end, a write with no undo step stored, the undo guard's refusals of the moves list's rows, and fund underfunded
/// over several categories. Each test has a database of its own. All names and figures are invented.
/// </summary>
public class AllocationChangeClaimsTests
{
    private static List<string> Lines(JsonElement moves) => moves.GetProperty("lines").EnumerateArray()
        .Select(l => $"{l.Str("line")} {(l.GetProperty("kind").ValueKind == JsonValueKind.Null ? "-" : l.Str("kind"))} {l.Cents("beforeCents")}>{l.Cents("afterCents")}")
        .ToList();

    private static async Task<List<string>> LinesAsync(TestApi api, string month, Guid categoryId) =>
        Lines(await api.Get($"/api/budget/{month}/categories/{categoryId}/moves"));

    /// <summary>A database of its own whose clock moves on every read, so the rows of one write after another are ordered.</summary>
    private static FixedDateApp NewApp(string today) =>
        new(new SteppingClock(new DateTimeOffset(DateTime.Parse(today, System.Globalization.CultureInfo.InvariantCulture).AddHours(9), TimeSpan.Zero)));

    /// <summary>A scope working in the default budget, outside any request, so no one is signed in.</summary>
    private static async Task InScopeAsync(IServiceProvider services, Func<IServiceProvider, Task> action)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(TestHost.DefaultBudgetId);
        await action(scope.ServiceProvider);
    }

    [Fact]
    public async Task Funding_a_fortnight_over_the_month_end_writes_one_funded_period_row_in_each_month()
    {
        // Friday weeks; 25.00 a week set aside, 50.00 already in December: the fortnight from 28 December adds 50.00 to
        // December and 50.00 to January.
        using var app = NewApp("2026-12-28");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var food = await app.Category("Groceries");
        await app.Api.Ok(app.Api.Put($"/api/categories/{food}/need", new { kind = "weekly", amountCents = 2_500, mode = "setAside" }));
        await app.Allocate("2026-12", food, 5_000);

        var answer = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = food, scale = "fortnight" }));

        Assert.Equal(2, answer.GetProperty("parts").GetArrayLength());
        Assert.Equal(["change fundedPeriod 5000>10000", "change set 0>5000"], await LinesAsync(app.Api, "2026-12", food));
        Assert.Equal(["change fundedPeriod 0>5000"], await LinesAsync(app.Api, "2027-01", food));
    }

    [Fact]
    public async Task An_allocation_written_with_no_one_signed_in_records_no_undo_step_but_still_writes_its_row()
    {
        using var app = NewApp("2026-11-20");
        var groceries = await app.Category("Groceries");

        await InScopeAsync(app.Services, async s =>
        {
            var journal = s.GetRequiredService<UndoJournal>();
            Assert.Null(journal.UserId());
            await s.GetRequiredService<BudgetService>().SetAllocationAsync(new YearMonth(2026, 11), groceries, new AllocationInput(12_000));
            Assert.Null(journal.LastStepId);
        });

        Assert.Equal(["change set 0>12000"], await LinesAsync(app.Api, "2026-11", groceries));
        await app.WithDbAsync(async db => Assert.False(await db.Set<UndoStep>().AnyAsync()));
    }

    [Fact]
    public async Task Fund_underfunded_over_several_categories_writes_one_funded_row_each_and_no_gap_line()
    {
        // 600.00 in hand: Rent needs 300.00, Power 200.00 and Water 150.00 (50.00 already there), so Water is funded last
        // and only in part.
        using var app = NewApp("2026-11-20");
        await app.Api.CreateAccount("Everyday", openingCents: 60_000, asAt: "2026-11-01");
        var rent = await app.Category("Rent");
        var power = await app.Category("Power");
        var water = await app.Category("Water");
        await app.SetNeed(rent, "monthly", 30_000);
        await app.SetNeed(power, "monthly", 20_000);
        await app.SetNeed(water, "monthly", 15_000);
        await app.Allocate("2026-11", water, 5_000);

        var funded = await app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded", new { }));

        Assert.Equal(55_000, funded.Cents("allocatedCents"));
        Assert.Equal(["change fundedUnderfunded 0>30000"], await LinesAsync(app.Api, "2026-11", rent));
        Assert.Equal(["change fundedUnderfunded 0>20000"], await LinesAsync(app.Api, "2026-11", power));
        Assert.Equal(["change fundedUnderfunded 5000>10000", "change set 0>5000"], await LinesAsync(app.Api, "2026-11", water));
    }

    // ---- The undo guard and the moves list's rows (UndoJournal.RequireOnlyChangesOfKind) ----

    private static AllocationChange NewRow(Guid categoryId) => new()
    {
        Month = 202611, CategoryId = categoryId, BeforeCents = 0, AfterCents = 1_000, Kind = AllocationChangeKind.Set, AtTicks = 1,
    };

    [Fact]
    public async Task A_register_step_refuses_an_added_moves_list_row_and_an_allocation_step_takes_it()
    {
        using var app = NewApp("2026-11-20");
        var groceries = await app.Category("Groceries");

        await InScopeAsync(app.Services, async s =>
        {
            s.GetRequiredService<AppDbContext>().Add(NewRow(groceries));
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => s.GetRequiredService<UndoJournal>().RecordAsync(UndoKind.Register));
            Assert.Contains(nameof(AllocationChange), refusal.Message);
        });
        await InScopeAsync(app.Services, async s =>
        {
            s.GetRequiredService<AppDbContext>().Add(NewRow(groceries));
            await s.GetRequiredService<UndoJournal>().RecordAsync(UndoKind.Allocation);
        });
    }

    [Fact]
    public async Task An_allocation_step_refuses_a_changed_moves_list_row()
    {
        using var app = NewApp("2026-11-20");
        var groceries = await app.Category("Groceries");
        await app.Allocate("2026-11", groceries, 10_000);

        await InScopeAsync(app.Services, async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            (await db.Set<AllocationChange>().SingleAsync()).AfterCents = 99;
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => s.GetRequiredService<UndoJournal>().RecordAsync(UndoKind.Allocation));
            Assert.Contains(nameof(AllocationChange), refusal.Message);
        });
    }

    [Fact]
    public async Task An_allocation_step_refuses_a_deleted_moves_list_row()
    {
        using var app = NewApp("2026-11-20");
        var groceries = await app.Category("Groceries");
        await app.Allocate("2026-11", groceries, 10_000);

        await InScopeAsync(app.Services, async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            db.Remove(await db.Set<AllocationChange>().SingleAsync());
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => s.GetRequiredService<UndoJournal>().RecordAsync(UndoKind.Allocation));
            Assert.Contains(nameof(AllocationChange), refusal.Message);
        });
    }
}
