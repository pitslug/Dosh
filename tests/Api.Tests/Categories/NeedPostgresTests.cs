using System.Net;
using Budgeting.Api.Categories;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;
using Microsoft.EntityFrameworkCore;
using NeedRow = Budgeting.Api.Categories.Need;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// Races on a category's need, and the <c>NeedOneWriter</c> migration, on Postgres. The test host shares one sqlite
/// connection, so a race between two serialisable transactions can only be run where TEST_POSTGRES is set (CI). Each race
/// holds the first write just before its save, runs the second request to its end, then lets the first save: one of the
/// two answers 409 and neither 500, and the category is left with one need. All names are invented.
/// </summary>
public class NeedPostgresTests
{
    private const string Today = "2026-12-10";

    private static object ByDate(long amountCents) =>
        new { kind = "byDate", amountCents, byDate = new { repeat = "months", nextDue = "2027-01-07", everyMonths = 1 } };

    private static bool Saves(DbContext db, long amountCents) =>
        db.ChangeTracker.Entries<NeedRow>().Any(e => e.State == EntityState.Added && e.Entity.AmountCents == amountCents)
        || db.ChangeTracker.Entries<ScheduledItem>().Any(e => e.State == EntityState.Added && e.Entity.AmountCents == amountCents);

    private static async Task AssertOneWins(HttpResponseMessage first, HttpResponseMessage? second)
    {
        Assert.NotNull(second);
        var statuses = new[] { first.StatusCode, second!.StatusCode }.OrderBy(s => s).ToList();
        Assert.True(statuses.SequenceEqual([HttpStatusCode.OK, HttpStatusCode.Conflict]),
            $"{(int)first.StatusCode} {await first.Content.ReadAsStringAsync()} / {(int)second.StatusCode} {await second.Content.ReadAsStringAsync()}");
    }

    [PostgresFact]
    public async Task Two_need_writes_on_one_category_at_once_leave_one_need_and_answer_409_not_500()
    {
        TestApi? api = null;
        Guid category = default;
        HttpResponseMessage? second = null;
        var hook = new SaveHook(db => Saves(db, 1_111), async () => second = await api!.Put($"/api/categories/{category}/need", new { kind = "weekly", amountCents = 2_222 }));
        using var app = new FixedDateApp(Today, hook);
        api = app.Api;
        category = await app.Category(BudgetKit.Name("Raced"));

        var first = await api.Put($"/api/categories/{category}/need", new { kind = "monthly", amountCents = 1_111 });

        Assert.True(hook.Ran);
        await AssertOneWins(first, second);
        await app.WithDbAsync(async db => Assert.Single(await db.Set<NeedRow>().IgnoreQueryFilters().Where(n => n.CategoryId == category).ToListAsync()));
    }

    [PostgresFact]
    public async Task A_need_write_racing_a_new_need_by_a_date_through_scheduled_items_leaves_one_and_answers_409_not_500()
    {
        TestApi? api = null;
        Guid category = default;
        HttpResponseMessage? second = null;
        var hook = new SaveHook(db => Saves(db, 1_111), async () => second = await api!.Post("/api/scheduled-items", new
        {
            kind = "bill", name = "Water", amountCents = 2_222, categoryId = category, startDate = "2027-01-07",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 7 },
        }));
        using var app = new FixedDateApp(Today, hook);
        api = app.Api;
        category = await app.Category(BudgetKit.Name("Raced"));

        var first = await api.Put($"/api/categories/{category}/need", ByDate(1_111));

        Assert.True(hook.Ran);
        await AssertOneWins(first, second);
        await app.WithDbAsync(async db =>
            Assert.Single(await db.Set<ScheduledItem>().IgnoreQueryFilters().Where(s => s.CategoryId == category).ToListAsync()));
    }

    [PostgresFact]
    public async Task A_need_write_racing_a_buffer_nomination_leaves_the_buffer_without_a_need_and_answers_409_not_500()
    {
        TestApi? api = null;
        Guid category = default;
        HttpResponseMessage? second = null;
        var hook = new SaveHook(db => Saves(db, 1_111), async () => second = await api!.Patch($"/api/categories/{category}", new { isMonthlyBuffer = true }));
        using var app = new FixedDateApp(Today, hook);
        api = app.Api;
        category = await app.Category(BudgetKit.Name("Raced"));

        var first = await api.Put($"/api/categories/{category}/need", new { kind = "weekly", amountCents = 1_111 });

        Assert.True(hook.Ran);
        await AssertOneWins(first, second);
        await app.WithDbAsync(async db =>
        {
            var flagged = (await db.Set<Category>().IgnoreQueryFilters().SingleAsync(c => c.Id == category)).IsMonthlyBuffer;
            var hasNeed = await db.Set<NeedRow>().IgnoreQueryFilters().AnyAsync(n => n.CategoryId == category);
            Assert.False(flagged && hasNeed);
        });
    }

    [PostgresFact]
    public async Task The_migration_keeps_one_need_by_a_date_per_category_by_the_rule_and_adds_the_unique_index()
    {
        await using var db = new SeveralBudgetsMigrationTests.ThrowawayDatabase();
        await db.CreateAsync();
        await db.MigrateAsync("MonthlyBuffer");

        Guid budget = Guid.NewGuid(), group = Guid.NewGuid(), category = Guid.NewGuid(), other = Guid.NewGuid(), pair = Guid.NewGuid(), pairNeed = Guid.NewGuid();
        var inactive = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var kept = Guid.Parse("a0000000-0000-0000-0000-000000000000");
        var later = Guid.Parse("ffffffff-0000-0000-0000-000000000000");
        var alone = Guid.NewGuid();
        await db.ExecuteAsync($"""
            INSERT INTO "Budgets" ("Id", "Name", "NormalisedName", "WeekCountWeekday", "CreatedAt") VALUES ('{budget}', 'Budget', 'BUDGET', 'Friday', now());
            INSERT INTO "CategoryGroups" ("Id", "BudgetId", "Name", "SortOrder") VALUES ('{group}', '{budget}', 'Bills', 0);
            INSERT INTO "Categories" ("Id", "BudgetId", "GroupId", "Name", "Kind", "Priority", "SortOrder", "IsHidden", "IsMonthlyBuffer") VALUES
                ('{category}', '{budget}', '{group}', 'Streaming', 'Normal', 'Important', 0, FALSE, FALSE),
                ('{other}', '{budget}', '{group}', 'Water', 'Normal', 'Important', 1, FALSE, FALSE),
                ('{pair}', '{budget}', '{group}', 'Gas', 'Normal', 'Important', 2, FALSE, FALSE);
            INSERT INTO "Needs" ("Id", "BudgetId", "CategoryId", "Kind", "AmountCents", "Mode") VALUES ('{pairNeed}', '{budget}', '{pair}', 'Weekly', 2500, 'TopUp');
            INSERT INTO "ScheduledItems" ("Id", "BudgetId", "Kind", "Name", "AmountCents", "CategoryId", "StartDate", "IsActive",
                    "Pattern", "EveryN", "DayOfMonth", "OffsetDays", "WeekendRule", "Mode") VALUES
                ('{inactive}', '{budget}', 'Bill', 'A', 100, '{category}', '2026-11-03', FALSE, 'MonthlyOnDay', 1, 3, 0, 'None', 'TopUp'),
                ('{later}', '{budget}', 'Bill', 'B', 100, '{category}', '2026-11-09', TRUE, 'MonthlyOnDay', 1, 9, 0, 'None', 'TopUp'),
                ('{kept}', '{budget}', 'Bill', 'C', 100, '{category}', '2026-11-20', TRUE, 'MonthlyOnDay', 1, 20, 0, 'None', 'TopUp'),
                ('{alone}', '{budget}', 'Bill', 'D', 100, '{other}', '2026-11-20', TRUE, 'MonthlyOnDay', 1, 20, 0, 'None', 'TopUp'),
                ('{Guid.NewGuid()}', '{budget}', 'Bill', 'F', 100, '{pair}', '2026-11-20', TRUE, 'MonthlyOnDay', 1, 20, 0, 'None', 'TopUp'),
                ('{Guid.NewGuid()}', '{budget}', 'Pay', 'Pay, Alex', 100, NULL, '2026-11-06', TRUE, 'MonthlyOnDay', 1, 6, 0, 'None', 'TopUp'),
                ('{Guid.NewGuid()}', '{budget}', 'Pay', 'Pay, Sam', 100, NULL, '2026-11-06', TRUE, 'MonthlyOnDay', 1, 6, 0, 'None', 'TopUp');
            """);

        await db.MigrateAsync();

        var left = (await db.QueryAsync("""SELECT "Id" FROM "ScheduledItems" WHERE "Kind" = 'Bill' ORDER BY "Id" """)).Select(r => (Guid)r[0]!).ToHashSet();
        Assert.Equal(new HashSet<Guid> { kept, alone }, left);
        Assert.Equal(2, (await db.QueryAsync("""SELECT 1 FROM "ScheduledItems" WHERE "Kind" = 'Pay' """)).Count);
        // A Need row and a need by a date on one category: the Need row wins.
        Assert.Single(await db.QueryAsync($"""SELECT 1 FROM "Needs" WHERE "Id" = '{pairNeed}' """));
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.ExecuteAsync($"""
            INSERT INTO "ScheduledItems" ("Id", "BudgetId", "Kind", "Name", "AmountCents", "CategoryId", "StartDate", "IsActive",
                    "Pattern", "EveryN", "DayOfMonth", "OffsetDays", "WeekendRule", "Mode")
                VALUES ('{Guid.NewGuid()}', '{budget}', 'Bill', 'E', 100, '{other}', '2026-11-20', TRUE, 'MonthlyOnDay', 1, 20, 0, 'None', 'TopUp');
            """));
    }
}
