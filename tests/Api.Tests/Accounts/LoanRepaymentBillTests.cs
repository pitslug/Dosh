using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// A loan's repayment is a need by a date (a bill in code) on its payment category, made from the loan's terms (brief 5.6),
/// created top up and never matched to a repayment (docs/SPEC.md 4.15).
/// </summary>
public class LoanRepaymentBillTests
{
    private static object Terms(long repaymentCents = 320000, string frequency = "monthly", string nextDue = "2026-12-01") =>
        new { rateBasisPoints = 550, repaymentCents, frequency, nextDue };

    /// <summary>What the account window sends when the next repayment date was not edited: the terms without it.</summary>
    private static object Repayment(long repaymentCents = 320000, string frequency = "monthly") =>
        new { rateBasisPoints = 550, repaymentCents, frequency };

    private static async Task<JsonElement> LoanView(FixedDateApp app, Guid loan) => (await app.Api.Account(loan)).GetProperty("loan");

    /// <summary>The date the loan's terms hold, read straight from the database.</summary>
    private static async Task<DateOnly?> OwnDate(FixedDateApp app, Guid loan)
    {
        DateOnly? own = null;
        await app.WithDbAsync(async db => own = (await db.Set<Budgeting.Api.Accounts.LoanTerms>().AsNoTracking().SingleAsync(t => t.AccountId == loan)).OwnNextDue);
        return own;
    }

    /// <summary>One holder at a time: never a need by a date shown on the category and a date on the terms together.</summary>
    private static async Task AssertOneHolder(FixedDateApp app, Guid loan, Guid category)
    {
        var shown = await BillOf(app, category) is not null && (await app.Month("2026-12")).CategoryIn(category).GetProperty("need") is { ValueKind: JsonValueKind.Object } need
            && need.Str("kind") == "bill";
        var own = await OwnDate(app, loan);
        Assert.False(shown && own is not null, $"Both hold a date: the need by a date and the terms ({own}).");
        Assert.True(shown || own is not null, "Neither holds a date.");
    }

    private static async Task<(Guid Loan, Guid Category)> NewLoan(FixedDateApp app, object? terms = null, long openingCents = -40000000)
    {
        var loan = await app.Api.CreateAccount("Home loan", group: "loan", openingCents: openingCents, asAt: "2026-11-01", loan: terms ?? Terms());
        return (loan, (await app.Api.Account(loan)).GetProperty("paymentCategoryId").GetGuid());
    }

    private static async Task<JsonElement?> BillOf(FixedDateApp app, Guid category)
    {
        var bills = (await app.Api.Get("/api/scheduled-items")).EnumerateArray()
            .Where(i => i.Str("kind") == "bill" && i.GetProperty("categoryId").GetGuid() == category).ToList();
        return bills.Count == 0 ? null : bills.Single();
    }

    [Fact]
    public async Task Adding_a_loan_makes_its_repayment_needed_and_critical_with_nothing_else_set()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (_, repayment) = await NewLoan(app);

        var december = await app.Month("2026-12");

        Assert.Equal(320000, december.Figures(repayment).Cents("neededCents"));
        Assert.Equal("critical", december.CategoryIn(repayment).Str("priority"));
        Assert.Equal("bill", december.CategoryIn(repayment).GetProperty("need").Str("kind"));
        Assert.Equal("topUp", december.CategoryIn(repayment).GetProperty("need").Str("mode"));
        Assert.Equal("topUp", (await BillOf(app, repayment))!.Value.Str("mode"));
        Assert.Equal("2026-12-01", december.CategoryIn(repayment).GetProperty("bill").Str("dueDate"));
    }

    [Fact]
    public async Task A_fortnightly_repayment_needs_three_repayments_in_a_month_that_holds_three()
    {
        using var app = new FixedDateApp("2026-12-01");
        var (_, repayment) = await NewLoan(app, Terms(100000, "fortnightly", "2026-12-02"));

        // 2, 16 and 30 December.
        Assert.Equal(300000, (await app.Month("2026-12")).Figures(repayment).Cents("neededCents"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_repayment_from_either_side_is_spending_on_the_category_and_moves_no_figure_or_date(bool fromTheLoansSide)
    {
        using var app = new FixedDateApp("2026-12-05");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-11-01");
        var (loan, repayment) = await NewLoan(app);
        var before = (await app.Month("2026-12")).Figures(repayment).Cents("neededCents");
        var nextDue = (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue");

        var paid = await app.Api.CreateTransaction(fromTheLoansSide
            ? new { accountId = loan, date = "2026-12-01", amountCents = 320000L, transferAccountId = cash, categoryId = repayment }
            : new { accountId = cash, date = "2026-12-01", amountCents = -320000L, transferAccountId = loan, categoryId = repayment });

        Assert.False(paid.TryGetProperty("scheduledItemId", out _));
        Assert.False(paid.TryGetProperty("scheduledDate", out _));
        // Today is 5 December, so the next date is January's by date alone, paid or not.
        Assert.Equal("2027-01-01", nextDue);
        Assert.Equal(nextDue, (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));
        // December's figure depends only on what came before December (SPEC 2.2).
        Assert.Equal(320000, before);
        var december = await app.Month("2026-12");
        Assert.Equal(before, december.Figures(repayment).Cents("neededCents"));
        Assert.Equal(-320000, december.Figures(repayment).Cents("activityCents"));
        Assert.Equal(320000, (await app.Month("2027-01")).Figures(repayment).Cents("neededCents"));
    }

    [Fact]
    public async Task Changing_the_repayment_moves_the_bill_until_the_owner_changes_the_bill_themselves()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app);

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(350000) }));
        var bill = (await BillOf(app, repayment))!.Value;
        Assert.Equal(350000, bill.Cents("amountCents"));

        // The owner pays more than the minimum, so the bill is theirs now and a later change of terms leaves it.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill.Id()}", new { amountCents = 400000 }));
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(360000) }));

        Assert.Equal(400000, (await BillOf(app, repayment))!.Value.Cents("amountCents"));
        Assert.Equal(360000, (await app.Api.Account(loan)).GetProperty("loan").Cents("repaymentCents"));
    }

    [Fact]
    public async Task The_owner_can_replace_the_bill_with_another_need_and_lower_the_priority()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app);
        var bill = (await BillOf(app, repayment))!.Value;

        await app.Api.Ok(app.Api.Delete($"/api/scheduled-items/{bill.Id()}"));
        await app.SetNeed(repayment, "monthly", 50000);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{repayment}", new { priority = "flexible" }));
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Repayment(330000) }));

        Assert.Null(await BillOf(app, repayment));
        // The deleted need's next date went to the loan's terms, which keep it under a monthly need.
        Assert.Equal("2026-12-01", (await LoanView(app, loan)).Str("nextDue"));
        var december = await app.Month("2026-12");
        Assert.Equal(50000, december.Figures(repayment).Cents("neededCents"));
        Assert.Equal("flexible", december.CategoryIn(repayment).Str("priority"));
    }

    [Fact]
    public async Task A_deleted_repayment_need_stays_deleted_when_the_loan_is_saved()
    {
        // Owner, 3 December 2026: deleting a loan's repayment need sticks; the need window can add one back.
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app);
        await app.Api.Ok(app.Api.Delete($"/api/scheduled-items/{(await BillOf(app, repayment))!.Value.Id()}"));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Repayment() }));
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Repayment(330000, "fortnightly") }));

        Assert.Null(await BillOf(app, repayment));
        Assert.Equal(0, (await app.Month("2026-12")).Figures(repayment).Cents("neededCents"));
        // Deleting the need handed its next date to the loan's terms, which hold it now; saving them without a date keeps it.
        Assert.Equal("2026-12-01", (await LoanView(app, loan)).Str("nextDue"));
        Assert.Equal(330000, (await LoanView(app, loan)).Cents("repaymentCents"));
    }

    [Fact]
    public async Task A_next_repayment_sent_for_a_loan_with_no_repayment_need_is_kept_on_the_loan_and_reads_back()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app);
        await app.Api.Ok(app.Api.Delete($"/api/scheduled-items/{(await BillOf(app, repayment))!.Value.Id()}"));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(330000, "fortnightly", "2026-12-15") }));

        Assert.Equal("2026-12-15", (await LoanView(app, loan)).Str("nextDue"));
        Assert.Equal(new DateOnly(2026, 12, 15), await OwnDate(app, loan));
        // Deleting the need sticks: the date makes no need.
        Assert.Null(await BillOf(app, repayment));
        Assert.Equal(330000, (await LoanView(app, loan)).Cents("repaymentCents"));
    }

    [Fact]
    public async Task Adding_a_need_by_a_date_to_a_loans_category_takes_the_date_off_the_loan()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app);
        await app.Api.Ok(app.Api.Delete($"/api/scheduled-items/{(await BillOf(app, repayment))!.Value.Id()}"));
        Assert.NotNull(await OwnDate(app, loan));

        await app.Api.Ok(app.Api.Post("/api/scheduled-items", new
        {
            kind = "bill", name = "Repayment", amountCents = 320000, categoryId = repayment, startDate = "2026-12-09",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 9 },
        }));

        Assert.Null(await OwnDate(app, loan));
        Assert.Equal("2026-12-09", (await LoanView(app, loan)).Str("nextDue"));
    }

    [Fact]
    public async Task Changing_a_loans_need_to_a_monthly_amount_keeps_its_next_date_on_the_loan()
    {
        using var app = new FixedDateApp("2026-12-05");
        var (loan, repayment) = await NewLoan(app, Terms(nextDue: "2026-12-01"));

        await app.SetNeed(repayment, "monthly", 320000);

        Assert.Null(await BillOf(app, repayment));
        Assert.Equal(new DateOnly(2027, 1, 1), await OwnDate(app, loan));
        Assert.Equal("2027-01-01", (await LoanView(app, loan)).Str("nextDue"));
        // The owner moves it; the date lands on the terms.
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(nextDue: "2027-01-08") }));
        Assert.Equal("2027-01-08", (await LoanView(app, loan)).Str("nextDue"));
        Assert.Null(await BillOf(app, repayment));
    }

    [Fact]
    public async Task Moving_a_need_by_a_date_off_and_onto_a_loans_category_hands_the_date_over()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app);
        var id = (await BillOf(app, repayment))!.Value.Id();
        var spare = await app.Api.Spending();

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new { categoryId = spare }));
        Assert.Equal(new DateOnly(2026, 12, 1), await OwnDate(app, loan));
        Assert.Equal("2026-12-01", (await LoanView(app, loan)).Str("nextDue"));

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new { categoryId = repayment, startDate = "2026-12-03", schedule = new { pattern = "monthlyOnDay", dayOfMonth = 3 } }));
        Assert.Null(await OwnDate(app, loan));
        Assert.Equal("2026-12-03", (await LoanView(app, loan)).Str("nextDue"));
    }

    [Fact]
    public async Task A_need_by_a_date_merged_onto_a_loans_category_takes_the_date_off_the_loan()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app);
        await app.Api.Ok(app.Api.Put($"/api/categories/{repayment}/need", new { kind = "none" }));
        Assert.Equal(new DateOnly(2026, 12, 1), await OwnDate(app, loan));
        var source = await app.Api.Spending();
        await app.Api.Ok(app.Api.Put($"/api/categories/{source}/need", new
        {
            kind = "byDate", amountCents = 320000, mode = "topUp", byDate = new { nextDue = "2026-12-07", repeat = "months", everyMonths = 1 },
        }));

        await app.Api.Ok(app.Api.Post($"/api/categories/{source}/merge", new { intoId = repayment }));

        Assert.Null(await OwnDate(app, loan));
        Assert.Equal("2026-12-07", (await LoanView(app, loan)).Str("nextDue"));
    }

    [Fact]
    public async Task A_loans_next_repayment_is_never_held_in_two_places()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app);
        await AssertOneHolder(app, loan, repayment);

        await app.Api.Ok(app.Api.Delete($"/api/scheduled-items/{(await BillOf(app, repayment))!.Value.Id()}"));
        await AssertOneHolder(app, loan, repayment);
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(nextDue: "2026-12-12") }));
        await AssertOneHolder(app, loan, repayment);
        await app.Api.Ok(app.Api.Put($"/api/categories/{repayment}/need", new
        {
            kind = "byDate", amountCents = 320000, mode = "topUp", byDate = new { nextDue = "2026-12-12", repeat = "months", everyMonths = 1 },
        }));
        await AssertOneHolder(app, loan, repayment);
        Assert.Equal("2026-12-12", (await LoanView(app, loan)).Str("nextDue"));
        await app.SetNeed(repayment, "fortnightly", 150000);
        await AssertOneHolder(app, loan, repayment);
        Assert.Equal("2026-12-12", (await LoanView(app, loan)).Str("nextDue"));
        await app.Api.Ok(app.Api.Put($"/api/categories/{repayment}/need", new { kind = "none" }));
        await AssertOneHolder(app, loan, repayment);
        Assert.Equal("2026-12-12", (await LoanView(app, loan)).Str("nextDue"));
    }

    [Fact]
    public async Task A_repayment_with_no_date_left_reports_none_and_a_new_frequency_restarts_it_from_today()
    {
        using var app = new FixedDateApp("2999-12-20");
        var (loan, repayment) = await NewLoan(app, Terms(nextDue: "2999-12-10"));
        // Monthly on the 10th: the next would be in January 3000, past the last date the app holds.
        Assert.Equal(JsonValueKind.Null, (await LoanView(app, loan)).GetProperty("nextDue").ValueKind);

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Repayment(80000, "weekly") }));

        // Weekly from the 10th, starting on its first date on or after today.
        Assert.Equal("2999-12-24", (await BillOf(app, repayment))!.Value.Str("startDate"));
        Assert.Equal("2999-12-24", (await LoanView(app, loan)).Str("nextDue"));
    }

    [Fact]
    public async Task A_loans_first_terms_need_a_next_repayment_date()
    {
        using var app = new FixedDateApp("2026-11-30");
        await TestApi.Problem(await app.Api.Post("/api/accounts", new
        {
            name = "Dateless loan", group = "loan", openingCents = -100000, asAt = "2026-11-01", loan = Repayment(),
        }), HttpStatusCode.BadRequest);
        var jar = await app.Api.CreateAccount("Dateless jar", openingCents: 0, asAt: "2026-11-01");

        var detail = await TestApi.Problem(await app.Api.Patch($"/api/accounts/{jar}", new { group = "loan", loan = Repayment() }), HttpStatusCode.BadRequest);

        Assert.Equal("loan.nextDue is required.", detail);
        Assert.Equal("cash", (await app.Api.Account(jar)).Str("group"));
    }

    [Fact]
    public async Task A_replacement_need_the_owner_later_removed_is_not_replaced_by_the_repayment_when_the_loan_is_saved()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app);
        await app.Api.Ok(app.Api.Delete($"/api/scheduled-items/{(await BillOf(app, repayment))!.Value.Id()}"));
        await app.SetNeed(repayment, "monthly", 50000);
        await app.Api.Ok(app.Api.Put($"/api/categories/{repayment}/need", new { kind = "none" }));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Repayment(330000) }));

        Assert.Null(await BillOf(app, repayment));
    }

    [Fact]
    public async Task Changing_how_often_a_loan_is_repaid_moves_the_schedule()
    {
        using var app = new FixedDateApp("2026-12-05");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-11-01");
        var (loan, repayment) = await NewLoan(app);
        await app.Api.CreateTransaction(new
        {
            accountId = cash, date = "2026-12-01", amountCents = -320000, transferAccountId = loan, categoryId = repayment,
        });

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(160000, "fortnightly", "2026-12-15") }));

        var bill = (await BillOf(app, repayment))!.Value;
        Assert.Equal("everyNWeeks", bill.GetProperty("schedule").Str("pattern"));
        Assert.Equal("2026-12-15", bill.Str("startDate"));
        Assert.Equal("2026-12-15", bill.Str("nextDue"));
        Assert.Equal(160000, bill.Cents("amountCents"));
    }

    [Fact]
    public async Task Saving_a_loan_with_the_next_due_date_it_reported_does_not_move_the_schedule()
    {
        using var app = new FixedDateApp("2027-01-05");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-11-01");
        var (loan, repayment) = await NewLoan(app);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-01", amountCents = -320000, transferAccountId = loan, categoryId = repayment });
        await app.Api.CreateTransaction(new { accountId = cash, date = "2027-01-01", amountCents = -320000, transferAccountId = loan, categoryId = repayment });
        var reported = (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue")!;
        Assert.Equal("2027-02-01", reported);

        // The account window sends back what it was shown, with a new repayment amount.
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(330000, "monthly", reported) }));
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(340000, "monthly", reported) }));

        var bill = (await BillOf(app, repayment))!.Value;
        Assert.Equal("2026-12-01", bill.Str("startDate"));
        Assert.Equal(340000, bill.Cents("amountCents"));
        Assert.Equal("2027-02-01", bill.Str("nextDue"));
    }

    [Fact]
    public async Task A_closed_loan_asks_for_nothing_and_asks_again_when_reopened()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app, openingCents: 0);

        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/close", null));
        Assert.Equal(0, (await app.Month("2026-12")).Figures(repayment).Cents("neededCents"));

        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/reopen", null));
        Assert.Equal(320000, (await app.Month("2026-12")).Figures(repayment).Cents("neededCents"));
    }

    [Fact]
    public async Task A_repayment_the_owner_switched_off_before_closing_stays_off_when_the_loan_is_reopened()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app, openingCents: 0);
        var id = (await BillOf(app, repayment))!.Value.Id();
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new { isActive = false }));
        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/close", null));

        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/reopen", null));

        Assert.False((await BillOf(app, repayment))!.Value.GetProperty("isActive").GetBoolean());
        Assert.Equal(0, (await app.Month("2026-12")).Figures(repayment).Cents("neededCents"));
    }

    [Fact]
    public async Task A_repayment_the_owner_switched_off_while_the_loan_was_closed_stays_off_when_it_is_reopened()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app, openingCents: 0);
        var id = (await BillOf(app, repayment))!.Value.Id();
        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/close", null));
        // On while closed, then off again: the owner's last word is off.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new { isActive = true }));
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new { isActive = false }));

        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/reopen", null));

        Assert.False((await BillOf(app, repayment))!.Value.GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task A_repayment_made_while_the_loan_was_closed_comes_on_when_it_is_reopened()
    {
        using var app = new FixedDateApp("2026-11-30");
        // A closed account with no transactions becomes a loan: its first terms make its repayment, switched off while it
        // is closed. (A deleted repayment is never made again by saving the terms.)
        var account = await app.Api.CreateAccount("Old jar", openingCents: 0, asAt: "2026-11-01");
        await app.Api.Ok(app.Api.Post($"/api/accounts/{account}/close", null));
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{account}", new { group = "loan", loan = Terms(330000) }));
        var repayment = (await app.Api.Account(account)).GetProperty("paymentCategoryId").GetGuid();
        Assert.False((await BillOf(app, repayment))!.Value.GetProperty("isActive").GetBoolean());

        await app.Api.Ok(app.Api.Post($"/api/accounts/{account}/reopen", null));

        Assert.True((await BillOf(app, repayment))!.Value.GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task The_upgrade_marks_the_off_repayments_of_closed_loans_only_so_reopening_them_works_as_before()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (closed, closedRepayment) = await NewLoan(app, openingCents: 0);
        var open = await app.Api.CreateAccount("Ute loan", group: "loan", openingCents: 0, asAt: "2026-11-01", loan: Terms());
        var openRepayment = (await app.Api.Account(open)).GetProperty("paymentCategoryId").GetGuid();
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{(await BillOf(app, openRepayment))!.Value.Id()}", new { isActive = false }));
        await app.Api.Ok(app.Api.Post($"/api/accounts/{closed}/close", null));
        // As the data stood before this change: nothing recorded why a repayment was off.
        await app.WithDbAsync(async db =>
        {
            foreach (var bill in await db.Set<Budgeting.Api.Scheduled.ScheduledItem>().ToListAsync()) bill.SwitchedOffByClose = false;
            await db.SaveChangesAsync();
        });

        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(Budgeting.Api.Data.Migrations.LoanRepaymentOffByClose.MarkSql));

        var marked = new Dictionary<Guid, bool>();
        await app.WithDbAsync(async db =>
        {
            foreach (var bill in await db.Set<Budgeting.Api.Scheduled.ScheduledItem>().AsNoTracking().ToListAsync()) marked[bill.CategoryId!.Value] = bill.SwitchedOffByClose;
        });
        Assert.True(marked[closedRepayment]);
        Assert.False(marked[openRepayment]);
        await app.Api.Ok(app.Api.Post($"/api/accounts/{closed}/reopen", null));
        Assert.True((await BillOf(app, closedRepayment))!.Value.GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task Renaming_a_loan_renames_what_its_bill_is_called_and_changing_its_kind_removes_the_bill()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app, openingCents: 0);

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { name = "Mortgage" }));
        Assert.Equal("Mortgage", (await BillOf(app, repayment))!.Value.Str("name"));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { group = "cash" }));
        Assert.Empty((await app.Api.Get("/api/scheduled-items")).EnumerateArray());
    }

    [Fact]
    public async Task A_negative_repayment_is_refused_and_a_cards_payment_category_takes_no_bill()
    {
        using var app = new FixedDateApp("2026-11-30");
        var card = await app.Api.CreateAccount("Rewards card", group: "credit", asAt: "2026-11-01");
        var cardPayment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();

        await TestApi.Problem(await app.Api.Post("/api/accounts", new
        {
            name = "Bad loan", group = "loan", openingCents = 0, asAt = "2026-11-01", loan = Terms(-1),
        }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await app.Api.Post("/api/scheduled-items", new
        {
            kind = "bill", name = "Card", amountCents = 1000, categoryId = cardPayment, startDate = "2026-12-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 1 },
        }), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_deleted_bill_is_not_made_again_from_an_old_next_due_date_and_asks_for_nothing()
    {
        using var app = new FixedDateApp("2027-06-10");
        var (loan, repayment) = await NewLoan(app);
        await app.Api.Ok(app.Api.Delete($"/api/scheduled-items/{(await BillOf(app, repayment))!.Value.Id()}"));
        // The deleted need's next date (from today) went to the loan's terms.
        Assert.Equal("2027-07-01", (await LoanView(app, loan)).Str("nextDue"));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Repayment(330000) }));

        // Deleting it sticks (owner, 3 December 2026), so no months of arrears and nothing next month either.
        Assert.Null(await BillOf(app, repayment));
        Assert.Equal(0, (await app.Month("2027-06")).Figures(repayment).Cents("neededCents"));
        Assert.Equal(0, (await app.Month("2027-07")).Figures(repayment).Cents("neededCents"));
    }

    [Fact]
    public async Task A_switched_off_bill_given_a_new_frequency_alone_repeats_from_its_next_date_on_or_after_today()
    {
        using var app = new FixedDateApp("2027-06-10");
        var (loan, repayment) = await NewLoan(app);
        var id = (await BillOf(app, repayment))!.Value.Id();
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new { isActive = false }));
        // Off, the account still reports the need's own next date: the 1st of each month from 1 December 2026.
        Assert.Equal("2027-07-01", (await LoanView(app, loan)).Str("nextDue"));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Repayment(160000, "fortnightly") }));

        // Fortnights from the date the account reported, so nothing before today is asked for.
        var bill = (await BillOf(app, repayment))!.Value;
        Assert.Equal("everyNWeeks", bill.GetProperty("schedule").Str("pattern"));
        Assert.Equal("2027-07-01", bill.Str("startDate"));
        Assert.False(bill.GetProperty("isActive").GetBoolean());
        Assert.Equal("2027-07-01", (await LoanView(app, loan)).Str("nextDue"));
    }

    [Fact]
    public async Task Changing_only_how_often_a_live_repayment_is_made_repeats_from_the_next_date_the_account_reports()
    {
        using var app = new FixedDateApp("2026-12-05");
        var (loan, repayment) = await NewLoan(app, Terms(nextDue: "2026-12-01"));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Repayment(160000, "fortnightly") }));

        var bill = (await BillOf(app, repayment))!.Value;
        Assert.Equal("everyNWeeks", bill.GetProperty("schedule").Str("pattern"));
        Assert.Equal("2027-01-01", bill.Str("startDate"));
        Assert.Equal(160000, bill.Cents("amountCents"));
        Assert.Equal("2027-01-01", (await LoanView(app, loan)).Str("nextDue"));
    }

    [Fact]
    public async Task Saving_a_loans_amount_without_a_date_keeps_its_schedule_and_the_amount_follows()
    {
        using var app = new FixedDateApp("2026-12-05");
        var (loan, repayment) = await NewLoan(app, Terms(nextDue: "2026-12-01"));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Repayment(330000) }));

        var bill = (await BillOf(app, repayment))!.Value;
        Assert.Equal("2026-12-01", bill.Str("startDate"));
        Assert.Equal(330000, bill.Cents("amountCents"));
        Assert.Equal("2027-01-01", (await LoanView(app, loan)).Str("nextDue"));
    }

    [Fact]
    public async Task A_closed_loan_reports_its_repayment_needs_own_next_date_wherever_the_owner_moves_it()
    {
        using var app = new FixedDateApp("2027-03-10");
        var (loan, repayment) = await NewLoan(app, Terms(nextDue: "2026-12-01"), openingCents: 0);
        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/close", null));

        // Not the date the loan was added with: the need is the only holder of the schedule.
        Assert.Equal("2027-04-01", (await LoanView(app, loan)).Str("nextDue"));

        var id = (await BillOf(app, repayment))!.Value.Id();
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new { startDate = "2027-03-15", schedule = new { pattern = "monthlyOnDay", dayOfMonth = 15 } }));
        Assert.Equal("2027-03-15", (await LoanView(app, loan)).Str("nextDue"));

        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/reopen", null));
        Assert.Equal("2027-03-15", (await LoanView(app, loan)).Str("nextDue"));
        Assert.Equal("2027-03-15", (await BillOf(app, repayment))!.Value.Str("startDate"));
    }

    [Fact]
    public async Task A_next_due_date_the_owner_gives_is_taken_as_given_even_when_it_has_passed()
    {
        using var app = new FixedDateApp("2026-12-05");
        var (loan, repayment) = await NewLoan(app, Terms(nextDue: "2026-12-01"));
        // Switched off, so only the changed date (not an active bill) says the date is the owner's.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{(await BillOf(app, repayment))!.Value.Id()}", new { isActive = false }));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(160000, "fortnightly", "2026-12-03") }));

        // 3 December is not skipped.
        Assert.Equal("2026-12-03", (await BillOf(app, repayment))!.Value.Str("startDate"));
    }

    [Fact]
    public async Task Changing_the_frequency_of_a_live_repayment_takes_the_date_sent_as_given()
    {
        using var app = new FixedDateApp("2026-12-05");
        var (loan, repayment) = await NewLoan(app, Terms(nextDue: "2026-12-01"));
        // Nothing is overdue: the account reports the first date on or after today.
        Assert.Equal("2027-01-01", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(160000, "fortnightly", "2026-12-01") }));

        var bill = (await BillOf(app, repayment))!.Value;
        Assert.Equal("everyNWeeks", bill.GetProperty("schedule").Str("pattern"));
        Assert.Equal("2026-12-01", bill.Str("startDate"));
        Assert.Equal("2026-12-15", bill.Str("nextDue"));
    }

    [Fact]
    public async Task A_loan_reopened_months_later_does_not_owe_the_repayments_it_missed_while_closed()
    {
        using var app = new FixedDateApp("2027-10-10");
        var (loan, repayment) = await NewLoan(app, Terms(nextDue: "2027-03-01"), openingCents: 0);
        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/close", null));

        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/reopen", null));

        var bill = (await BillOf(app, repayment))!.Value;
        Assert.Equal("2027-11-01", bill.Str("startDate"));
        Assert.Equal("2027-11-01", bill.Str("nextDue"));
        // Nothing from the closed time: October is before the cycle of 1 November, which asks for one repayment.
        Assert.Equal(0, (await app.Month("2027-10")).Figures(repayment).Cents("neededCents"));
        Assert.Equal(320000, (await app.Month("2027-11")).Figures(repayment).Cents("neededCents"));
    }

    [Fact]
    public async Task Saving_a_loan_with_the_same_frequency_and_date_never_undoes_the_owners_schedule()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app);
        var id = (await BillOf(app, repayment))!.Value.Id();
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new
        {
            startDate = "2026-12-20", schedule = new { pattern = "monthlyOnDay", dayOfMonth = 20 }, isActive = false,
        }));

        // With the bill off the account still reports the need's own date; the window sends only the new amount.
        var reported = (await LoanView(app, loan)).Str("nextDue")!;
        Assert.Equal("2026-12-20", reported);
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Repayment(330000) }));
        // A caller that sends back the date it was shown changes nothing either.
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(330000, "monthly", reported) }));

        var bill = (await BillOf(app, repayment))!.Value;
        Assert.Equal(20, bill.GetProperty("schedule").GetProperty("dayOfMonth").GetInt32());
        Assert.Equal("2026-12-20", bill.Str("startDate"));
        Assert.Equal(330000, bill.Cents("amountCents"));
    }

    [Fact]
    public async Task The_amount_does_not_follow_a_change_of_frequency_when_the_owner_moved_the_schedule()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app);
        var id = (await BillOf(app, repayment))!.Value.Id();
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new
        {
            startDate = "2026-12-15", schedule = new { pattern = "monthlyOnDay", dayOfMonth = 15, weekendRule = "nextWeekday" },
        }));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(160000, "fortnightly", "2026-12-15") }));

        // Halving the amount on a schedule that is still monthly would halve what is set aside.
        var bill = (await BillOf(app, repayment))!.Value;
        Assert.Equal("monthlyOnDay", bill.GetProperty("schedule").Str("pattern"));
        Assert.Equal(320000, bill.Cents("amountCents"));
    }

    [Fact]
    public async Task Reopening_a_loan_that_is_already_open_leaves_what_it_asks_alone()
    {
        using var app = new FixedDateApp("2026-12-05");
        var (loan, repayment) = await NewLoan(app, Terms(nextDue: "2026-10-01"));
        var owed = (await app.Month("2026-12")).Figures(repayment).Cents("neededCents");
        // December asks only for its own repayment; nothing from October or November is ever asked for again.
        Assert.Equal(320000, owed);

        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/reopen", null));

        Assert.Equal("2026-10-01", (await BillOf(app, repayment))!.Value.Str("startDate"));
        Assert.Equal(owed, (await app.Month("2026-12")).Figures(repayment).Cents("neededCents"));
    }
}
