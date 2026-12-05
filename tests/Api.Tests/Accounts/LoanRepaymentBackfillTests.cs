using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// The one-off start-up step that gives a loan from before repayments were made automatically its repayment need
/// (`LoanRepaymentBackfill`), and never brings back one the owner deleted (owner, 3 December 2026).
/// </summary>
public class LoanRepaymentBackfillTests
{
    private static object Terms(long repaymentCents = 320000, string frequency = "monthly", string nextDue = "2026-12-01") =>
        new { rateBasisPoints = 550, repaymentCents, frequency, nextDue };

    private static async Task<(Guid Loan, Guid Category)> NewLoan(TestApi api, string name = "Home loan", object? terms = null)
    {
        var loan = await api.CreateAccount(name, group: "loan", openingCents: -40000000, asAt: "2026-11-01", loan: terms ?? Terms());
        return (loan, (await api.Account(loan)).GetProperty("paymentCategoryId").GetGuid());
    }

    private static async Task<List<JsonElement>> BillsOf(TestApi api, Guid category) =>
        (await api.Get("/api/scheduled-items")).EnumerateArray()
            .Where(i => i.Str("kind") == "bill" && i.GetProperty("categoryId").GetGuid() == category).ToList();

    /// <summary>
    /// Makes the loan look as one saved before repayments were made: its repayment row gone, never marked made, and the
    /// next-due date it was saved with on its terms, as the <c>LoanScheduleHeldOnce</c> migration leaves it.
    /// </summary>
    private static Task AsFromBeforeTheChange(FixedDateApp app, Guid loan, Guid category, Guid? budgetId = null, string savedWith = "2026-12-01") =>
        app.WithDbAsync(async db =>
        {
            db.RemoveRange(await db.Set<ScheduledItem>().Where(s => s.CategoryId == category).ToListAsync());
            var terms = await db.Set<LoanTerms>().SingleAsync(t => t.AccountId == loan);
            terms.RepaymentNeedMade = false;
            terms.OwnNextDue = DateOnly.Parse(savedWith, System.Globalization.CultureInfo.InvariantCulture);
            await db.SaveChangesAsync();
        }, budgetId);

    private static async Task<LoanTerms> TermsOf(FixedDateApp app, Guid loan)
    {
        LoanTerms? terms = null;
        await app.WithDbAsync(async db => terms = await db.Set<LoanTerms>().AsNoTracking().SingleAsync(t => t.AccountId == loan));
        return terms!;
    }

    [Fact]
    public async Task A_loan_from_before_the_change_gets_its_repayment_from_its_terms_at_start_up()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, category) = await NewLoan(app.Api, terms: Terms(250000, "fortnightly", "2026-12-04"));
        await AsFromBeforeTheChange(app, loan, category, savedWith: "2026-12-04");
        Assert.Empty(await BillsOf(app.Api, category));
        // While it waits, the account reports the date it was saved with.
        Assert.Equal("2026-12-04", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));

        var made = await LoanRepaymentBackfill.RunAsync(app.Services, NullLogger.Instance);

        Assert.Equal(1, made);
        var bill = Assert.Single(await BillsOf(app.Api, category));
        Assert.Equal(250000, bill.GetProperty("amountCents").GetInt64());
        Assert.Equal("topUp", bill.Str("mode"));
        Assert.Equal("2026-12-04", bill.Str("startDate"));
        Assert.Equal("everyNWeeks", bill.GetProperty("schedule").Str("pattern"));
        Assert.Equal(2, bill.GetProperty("schedule").GetProperty("everyN").GetInt32());
        // 4 and 18 December.
        Assert.Equal(500000, (await app.Month("2026-12")).Figures(category).Cents("neededCents"));
        var terms = await TermsOf(app, loan);
        Assert.True(terms.RepaymentNeedMade);
        // The repayment need is now the only holder of the date.
        Assert.Null(terms.OwnNextDue);
    }

    [Fact]
    public async Task A_repayment_the_owner_deleted_stays_deleted_at_start_up()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (_, category) = await NewLoan(app.Api);
        await app.Api.Ok(app.Api.Put($"/api/categories/{category}/need", new { kind = "none" }));

        var made = await LoanRepaymentBackfill.RunAsync(app.Services, NullLogger.Instance);

        Assert.Equal(0, made);
        Assert.Empty(await BillsOf(app.Api, category));
    }

    [Fact]
    public async Task Running_it_again_makes_nothing_more()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, category) = await NewLoan(app.Api);
        await AsFromBeforeTheChange(app, loan, category);

        Assert.Equal(1, await LoanRepaymentBackfill.RunAsync(app.Services, NullLogger.Instance));
        Assert.Equal(0, await LoanRepaymentBackfill.RunAsync(app.Services, NullLogger.Instance));

        Assert.Single(await BillsOf(app.Api, category));
    }

    [Fact]
    public async Task A_loan_whose_category_has_another_need_is_left_alone_and_marked()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, category) = await NewLoan(app.Api);
        await AsFromBeforeTheChange(app, loan, category);
        await app.Api.Ok(app.Api.Put($"/api/categories/{category}/need", new { kind = "monthly", amountCents = 300000, mode = "topUp" }));

        Assert.Equal(0, await LoanRepaymentBackfill.RunAsync(app.Services, NullLogger.Instance));

        Assert.Empty(await BillsOf(app.Api, category));
        var terms = await TermsOf(app, loan);
        Assert.True(terms.RepaymentNeedMade);
        // With no need by a date the terms stay the holder of the loan's next repayment.
        Assert.Equal(new DateOnly(2026, 12, 1), terms.OwnNextDue);
        Assert.Equal("2026-12-01", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));
    }

    [Fact]
    public async Task Every_budget_is_backfilled_and_a_closed_loan_gets_its_repayment_switched_off()
    {
        using var app = new FixedDateApp("2026-11-30");
        var other = await BudgetKit.CreateBudgetAsync(app.Api.Client, "Backfill second");
        var otherApi = app.Api.ForBudget(other);
        var (loan, category) = await NewLoan(otherApi, "Car loan");
        await AsFromBeforeTheChange(app, loan, category, other);
        var (closedLoan, closedCategory) = await NewLoan(app.Api, "Old loan", Terms(10000));
        await AsFromBeforeTheChange(app, closedLoan, closedCategory);
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Account>().SingleAsync(a => a.Id == closedLoan)).IsClosed = true;
            await db.SaveChangesAsync();
        });

        Assert.Equal(2, await LoanRepaymentBackfill.RunAsync(app.Services, NullLogger.Instance));

        Assert.Single(await BillsOf(otherApi, category));
        var off = Assert.Single(await BillsOf(app.Api, closedCategory));
        Assert.False(off.GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task The_migration_marks_only_loans_whose_category_holds_a_need()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (withBill, _) = await NewLoan(app.Api, "With bill");
        var (withNeed, needCategory) = await NewLoan(app.Api, "With need");
        await app.Api.Ok(app.Api.Put($"/api/categories/{needCategory}/need", new { kind = "monthly", amountCents = 300000, mode = "topUp" }));
        var (without, withoutCategory) = await NewLoan(app.Api, "Without");
        await AsFromBeforeTheChange(app, without, withoutCategory);
        await app.WithDbAsync(async db =>
        {
            foreach (var t in await db.Set<LoanTerms>().ToListAsync()) t.RepaymentNeedMade = false;
            await db.SaveChangesAsync();
        });

        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(Budgeting.Api.Data.Migrations.LoanRepaymentNeedMade.MarkSql));

        await app.WithDbAsync(async db =>
        {
            var made = await db.Set<LoanTerms>().ToDictionaryAsync(t => t.AccountId, t => t.RepaymentNeedMade);
            Assert.True(made[withBill]);
            Assert.True(made[withNeed]);
            Assert.False(made[without]);
        });
    }

    [Fact]
    public async Task At_start_up_a_date_beside_a_readable_need_by_a_date_is_handed_to_it_and_every_other_date_is_kept()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (withBill, _) = await NewLoan(app.Api, "Bill loan");
        var (withNeed, needCategory) = await NewLoan(app.Api, "Need loan");
        await app.Api.Ok(app.Api.Put($"/api/categories/{needCategory}/need", new { kind = "monthly", amountCents = 300000, mode = "topUp" }));
        var (deleted, deletedCategory) = await NewLoan(app.Api, "Deleted loan");
        await app.Api.Ok(app.Api.Put($"/api/categories/{deletedCategory}/need", new { kind = "none" }));
        var (unreadable, unreadableCategory) = await NewLoan(app.Api, "Unreadable loan");
        // A Need row beside a stray need by a date: the Need row is what the category shows.
        var (both, bothCategory) = await NewLoan(app.Api, "Both loan");
        await app.WithDbAsync(async db =>
        {
            db.Add(new Budgeting.Api.Categories.Need { CategoryId = bothCategory, Kind = Budgeting.Api.Categories.NeedKind.Monthly, AmountCents = 1000 });
            // As the LoanScheduleHeldOnce migration leaves the data: every loan's terms still hold the date they were saved with.
            foreach (var t in await db.Set<LoanTerms>().ToListAsync()) t.OwnNextDue = new DateOnly(2026, 12, 20);
            await db.SaveChangesAsync();
            // A repayment holding a word the app does not know (a later version's, say).
            await db.Database.ExecuteSqlRawAsync("UPDATE \"ScheduledItems\" SET \"Pattern\" = {0} WHERE \"CategoryId\" = {1}", "Fortnightly", unreadableCategory);
        });
        var logs = new Budgeting.Api.Tests.Auth.LogCapture();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));

        Assert.Equal(0, await LoanRepaymentBackfill.RunAsync(app.Services, factory.CreateLogger("test")));

        Assert.Null((await TermsOf(app, withBill)).OwnNextDue);
        foreach (var kept in new[] { withNeed, deleted, unreadable, both })
            Assert.Equal(new DateOnly(2026, 12, 20), (await TermsOf(app, kept)).OwnNextDue);
        Assert.Equal("2026-12-20", (await app.Api.Account(unreadable)).GetProperty("loan").Str("nextDue"));
        Assert.Equal("2026-12-01", (await app.Api.Account(withBill)).GetProperty("loan").Str("nextDue"));
        var line = Assert.Single(logs.Lines, l => l.Contains("handed", StringComparison.Ordinal));
        Assert.Contains("handed to their needs at start-up 1 ", line, StringComparison.Ordinal);

        // Idempotent: a second start finds nothing more to hand over.
        var again = new Budgeting.Api.Tests.Auth.LogCapture();
        using var second = LoggerFactory.Create(b => b.AddProvider(again));
        await LoanRepaymentBackfill.RunAsync(app.Services, second.CreateLogger("test"));
        Assert.DoesNotContain(again.Lines, l => l.Contains("handed", StringComparison.Ordinal));
        Assert.Equal(new DateOnly(2026, 12, 20), (await TermsOf(app, unreadable)).OwnNextDue);
    }

    [Fact]
    public async Task A_stored_next_due_date_that_has_passed_starts_the_repayment_at_its_first_date_from_today()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, category) = await NewLoan(app.Api, terms: Terms(250000, "monthly", "2026-10-04"));
        await AsFromBeforeTheChange(app, loan, category, savedWith: "2026-10-04");

        Assert.Equal(1, await LoanRepaymentBackfill.RunAsync(app.Services, NullLogger.Instance));

        var bill = Assert.Single(await BillsOf(app.Api, category));
        Assert.Equal("2026-12-04", bill.Str("startDate"));
        Assert.Equal("monthlyOnDay", bill.GetProperty("schedule").Str("pattern"));
        Assert.Null((await TermsOf(app, loan)).OwnNextDue);
        Assert.Equal("2026-12-04", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));
        // November asks nothing for the dates before today that were never owed.
        Assert.Equal(0, (await app.Month("2026-11")).Figures(category).Cents("monthNeededCents"));
    }

    [Fact]
    public async Task A_budget_whose_backfill_fails_is_logged_by_type_and_id_and_the_others_still_get_theirs()
    {
        var race = new Budgeting.Api.Tests.Ingest.RaceBeforeSave();
        using var app = new FixedDateApp("2026-11-30", race);
        var other = await BudgetKit.CreateBudgetAsync(app.Api.Client, "Backfill fails");
        var (failing, failingCategory) = await NewLoan(app.Api.ForBudget(other), "Failing loan");
        await AsFromBeforeTheChange(app, failing, failingCategory, other);
        var (loan, category) = await NewLoan(app.Api, "Working loan");
        await AsFromBeforeTheChange(app, loan, category);
        race.When = db => db.ChangeTracker.Entries<ScheduledItem>().Any(e => e.State == EntityState.Added && e.Entity.CategoryId == failingCategory);
        // The save reaches the database and fails there: the loan's terms, which the save marks, are gone by then, so the
        // database changes no row for them and the save is refused.
        race.Race = () => app.WithDbAsync(async db =>
        {
            db.Remove(await db.Set<LoanTerms>().SingleAsync(t => t.AccountId == failing));
            await db.SaveChangesAsync();
        }, other);
        var logs = new Budgeting.Api.Tests.Auth.LogCapture();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));

        var made = await LoanRepaymentBackfill.RunAsync(app.Services, factory.CreateLogger("test"));

        Assert.True(race.Ran);
        Assert.Equal(1, made);
        Assert.Single(await BillsOf(app.Api, category));
        Assert.Empty(await BillsOf(app.Api.ForBudget(other), failingCategory));
        var line = Assert.Single(logs.Lines, l => l.StartsWith("Error ", StringComparison.Ordinal));
        Assert.Contains(other.ToString(), line, StringComparison.Ordinal);
        Assert.Contains(nameof(DbUpdateConcurrencyException), line, StringComparison.Ordinal);
        Assert.DoesNotContain("expected to affect", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_instance_making_the_same_repayment_at_once_is_a_clash_the_backfill_lets_go()
    {
        var race = new Budgeting.Api.Tests.Ingest.RaceBeforeSave();
        using var app = new FixedDateApp("2026-11-30", race);
        var (loan, category) = await NewLoan(app.Api);
        await AsFromBeforeTheChange(app, loan, category);
        race.When = db => db.ChangeTracker.Entries<ScheduledItem>().Any(e => e.State == EntityState.Added && e.Entity.CategoryId == category);
        // The other instance's backfill saves the same repayment first.
        race.Race = () => app.WithDbAsync(async db =>
        {
            db.Add(new ScheduledItem { Kind = ScheduledKind.Bill, Name = "Other instance", CategoryId = category, AmountCents = 320000, StartDate = new DateOnly(2026, 12, 1),
                Pattern = SchedulePatternKind.MonthlyOnDay, DayOfMonth = 1, EveryN = 1 });
            (await db.Set<LoanTerms>().SingleAsync(t => t.AccountId == loan)).RepaymentNeedMade = true;
            await db.SaveChangesAsync();
        });
        var logs = new Budgeting.Api.Tests.Auth.LogCapture();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));

        var made = await LoanRepaymentBackfill.RunAsync(app.Services, factory.CreateLogger("test"));

        Assert.True(race.Ran);
        Assert.Equal(0, made);
        Assert.Single(await BillsOf(app.Api, category));
        Assert.DoesNotContain(logs.Lines, l => l.StartsWith("Error ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Terms_with_nothing_to_make_a_repayment_on_are_marked_so_no_start_reads_them_again()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (noCategory, noCategoryPayment) = await NewLoan(app.Api, "No category loan");
        var (notLoan, notLoanPayment) = await NewLoan(app.Api, "Not a loan");
        await AsFromBeforeTheChange(app, noCategory, noCategoryPayment);
        await AsFromBeforeTheChange(app, notLoan, notLoanPayment);
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Account>().SingleAsync(a => a.Id == noCategory)).PaymentCategoryId = null;
            (await db.Set<Account>().SingleAsync(a => a.Id == notLoan)).Group = AccountGroup.Cash;
            await db.SaveChangesAsync();
        });

        Assert.Equal(0, await LoanRepaymentBackfill.RunAsync(app.Services, NullLogger.Instance));

        foreach (var id in new[] { noCategory, notLoan })
        {
            var terms = await TermsOf(app, id);
            Assert.True(terms.RepaymentNeedMade);
            Assert.Equal(new DateOnly(2026, 12, 1), terms.OwnNextDue);
        }
    }

    [Fact]
    public void It_runs_at_start_up()
    {
        using var app = new FixedDateApp("2026-11-30");
        Assert.Contains(app.Services.GetServices<IHostedService>(), s => s.GetType().Name == "LoanRepaymentStartup");
    }
}
