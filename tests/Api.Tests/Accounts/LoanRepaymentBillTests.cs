using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>A loan's repayment is a bill on its payment category, made from the loan's terms (brief 5.6).</summary>
public class LoanRepaymentBillTests
{
    private static object Terms(long repaymentCents = 320000, string frequency = "monthly", string nextDue = "2026-12-01") =>
        new { rateBasisPoints = 550, repaymentCents, frequency, nextDue };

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
        Assert.Equal("2026-12-01", december.CategoryIn(repayment).Str("dueDate"));
    }

    [Fact]
    public async Task A_fortnightly_repayment_needs_three_repayments_in_a_month_that_holds_three()
    {
        using var app = new FixedDateApp("2026-12-01");
        var (_, repayment) = await NewLoan(app, Terms(100000, "fortnightly", "2026-12-02"));

        // 2, 16 and 30 December.
        Assert.Equal(300000, (await app.Month("2026-12")).Figures(repayment).Cents("neededCents"));
    }

    [Fact]
    public async Task A_repayment_entered_from_the_cash_side_settles_the_loans_bill()
    {
        using var app = new FixedDateApp("2026-12-05");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-11-01");
        var (loan, repayment) = await NewLoan(app);

        var paid = await app.Api.CreateTransaction(new
        {
            accountId = cash, date = "2026-12-01", amountCents = -320000, transferAccountId = loan, categoryId = repayment,
        });

        Assert.Equal("2026-12-01", paid.Str("scheduledDate"));
        Assert.Equal("2027-01-01", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));
        // December's figure was fixed when December began, so paying it does not move it (SPEC 2.2).
        Assert.Equal(320000, (await app.Month("2026-12")).Figures(repayment).Cents("neededCents"));
        Assert.Equal(320000, (await app.Month("2027-01")).Figures(repayment).Cents("neededCents"));
    }

    [Fact]
    public async Task A_repayment_entered_from_the_loans_side_settles_the_bill_on_its_cash_leg()
    {
        using var app = new FixedDateApp("2026-12-05");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-11-01");
        var (loan, repayment) = await NewLoan(app);

        await app.Api.CreateTransaction(new
        {
            accountId = loan, date = "2026-12-01", amountCents = 320000, transferAccountId = cash, categoryId = repayment,
        });

        await app.WithDbAsync(async db =>
        {
            var cashLeg = await db.Set<Transaction>().SingleAsync(t => t.AccountId == cash && t.TransferAccountId == loan);
            var loanLeg = await db.Set<Transaction>().SingleAsync(t => t.AccountId == loan && t.TransferAccountId == cash);
            Assert.Equal(new DateOnly(2026, 12, 1), cashLeg.ScheduledDate);
            Assert.Null(loanLeg.ScheduledItemId);
        });
        Assert.Equal("2027-01-01", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));
    }

    [Fact]
    public async Task A_transfer_with_no_category_and_a_redraw_settle_nothing()
    {
        using var app = new FixedDateApp("2026-12-05");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-11-01");
        var savings = await app.Api.CreateAccount("Savings", asAt: "2026-11-01");
        var (loan, repayment) = await NewLoan(app);

        var between = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-01", amountCents = -320000, transferAccountId = savings });
        var redraw = await app.Api.CreateTransaction(new
        {
            accountId = cash, date = "2026-12-01", amountCents = 320000, transferAccountId = loan, categoryId = repayment,
        });

        Assert.Equal(JsonValueKind.Null, between.GetProperty("scheduledItemId").ValueKind);
        Assert.Equal(JsonValueKind.Null, redraw.GetProperty("scheduledItemId").ValueKind);
        Assert.Equal("2026-12-01", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));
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

        await app.Api.Ok(app.Api.Client.DeleteAsync($"/api/scheduled-items/{bill.Id()}"));
        await app.SetNeed(repayment, "monthly", 50000);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{repayment}", new { priority = "flexible" }));
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(330000) }));

        Assert.Null(await BillOf(app, repayment));
        var december = await app.Month("2026-12");
        Assert.Equal(50000, december.Figures(repayment).Cents("neededCents"));
        Assert.Equal("flexible", december.CategoryIn(repayment).Str("priority"));
    }

    [Fact]
    public async Task Saving_a_loan_that_has_no_need_at_all_gives_it_its_repayment_bill()
    {
        using var app = new FixedDateApp("2026-11-30");
        var (loan, repayment) = await NewLoan(app);
        await app.Api.Ok(app.Api.Client.DeleteAsync($"/api/scheduled-items/{(await BillOf(app, repayment))!.Value.Id()}"));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms() }));

        Assert.Equal(320000, (await BillOf(app, repayment))!.Value.Cents("amountCents"));
    }

    [Fact]
    public async Task Changing_how_often_a_loan_is_repaid_moves_the_schedule_and_keeps_earlier_repayments_linked()
    {
        using var app = new FixedDateApp("2026-12-05");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-11-01");
        var (loan, repayment) = await NewLoan(app);
        var paid = await app.Api.CreateTransaction(new
        {
            accountId = cash, date = "2026-12-01", amountCents = -320000, transferAccountId = loan, categoryId = repayment,
        });

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(160000, "fortnightly", "2026-12-15") }));

        var bill = (await BillOf(app, repayment))!.Value;
        Assert.Equal("everyNWeeks", bill.GetProperty("schedule").Str("pattern"));
        Assert.Equal("2026-12-15", bill.Str("startDate"));
        Assert.Equal("2026-12-15", bill.Str("nextDue"));
        Assert.Equal(160000, bill.Cents("amountCents"));
        await app.WithDbAsync(async db =>
            Assert.Equal(new DateOnly(2026, 12, 1), (await db.Set<Transaction>().SingleAsync(t => t.Id == paid.Id())).ScheduledDate));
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
    public async Task Renaming_a_loan_renames_its_bill_and_changing_its_kind_removes_the_bill()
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
        }), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_bill_made_again_from_an_old_next_due_date_starts_from_today_not_with_months_of_arrears()
    {
        using var app = new FixedDateApp("2027-06-10");
        var (loan, repayment) = await NewLoan(app);
        await app.Api.Ok(app.Api.Client.DeleteAsync($"/api/scheduled-items/{(await BillOf(app, repayment))!.Value.Id()}"));
        // With no bill the account reports the date stored when the loan was added, and the window sends it back.
        Assert.Equal("2026-12-01", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(330000) }));

        var bill = (await BillOf(app, repayment))!.Value;
        Assert.Equal("2027-07-01", bill.Str("startDate"));
        Assert.Equal("2027-07-01", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));
        // One repayment, due next month, saved for over two months: not seven months of arrears.
        Assert.Equal(165000, (await app.Month("2027-06")).Figures(repayment).Cents("neededCents"));
    }

    [Fact]
    public async Task A_switched_off_bill_rescheduled_from_an_old_date_also_starts_from_today()
    {
        using var app = new FixedDateApp("2027-06-10");
        var (loan, repayment) = await NewLoan(app);
        var id = (await BillOf(app, repayment))!.Value.Id();
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new { isActive = false }));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(160000, "fortnightly", "2026-12-01") }));

        // Fortnights counted from 1 December 2026: the first on or after 10 June 2027 is 15 June.
        var bill = (await BillOf(app, repayment))!.Value;
        Assert.Equal("2027-06-15", bill.Str("startDate"));
        Assert.False(bill.GetProperty("isActive").GetBoolean());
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
    public async Task An_overdue_repayment_is_not_skipped_when_the_frequency_of_a_live_bill_changes()
    {
        using var app = new FixedDateApp("2026-12-05");
        var (loan, repayment) = await NewLoan(app, Terms(nextDue: "2026-12-01"));
        // The bill is active and 1 December is unpaid, so the date the account reports is real, not stale.
        Assert.Equal("2026-12-01", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(160000, "fortnightly", "2026-12-01") }));

        var bill = (await BillOf(app, repayment))!.Value;
        Assert.Equal("everyNWeeks", bill.GetProperty("schedule").Str("pattern"));
        Assert.Equal("2026-12-01", bill.Str("nextDue"));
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
        // One repayment due next month, saved for over two months; not eight months of arrears.
        Assert.Equal(160000, (await app.Month("2027-10")).Figures(repayment).Cents("neededCents"));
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

        // With the bill off the account reports the stored 1 December, and the window sends it back with a new amount.
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(330000) }));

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
    public async Task Editing_a_bill_keeps_links_to_occurrences_before_its_start_date()
    {
        using var app = new FixedDateApp("2026-12-20");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-11-01");
        var (loan, repayment) = await NewLoan(app);
        var paid = await app.Api.CreateTransaction(new
        {
            accountId = cash, date = "2026-12-01", amountCents = -320000, transferAccountId = loan, categoryId = repayment,
        });
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(160000, "fortnightly", "2026-12-15") }));

        // Any later edit of the bill runs the same rule and leaves the earlier repayment linked.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{(await BillOf(app, repayment))!.Value.Id()}", new { amountCents = 170000 }));

        await app.WithDbAsync(async db =>
            Assert.Equal(new DateOnly(2026, 12, 1), (await db.Set<Transaction>().SingleAsync(t => t.Id == paid.Id())).ScheduledDate));
    }

    [Fact]
    public async Task Reopening_a_loan_that_is_already_open_leaves_what_it_owes_alone()
    {
        using var app = new FixedDateApp("2026-12-05");
        var (loan, repayment) = await NewLoan(app, Terms(nextDue: "2026-10-01"));
        var owed = (await app.Month("2026-12")).Figures(repayment).Cents("neededCents");
        Assert.Equal(960000, owed);

        await app.Api.Ok(app.Api.Post($"/api/accounts/{loan}/reopen", null));

        Assert.Equal("2026-10-01", (await BillOf(app, repayment))!.Value.Str("startDate"));
        Assert.Equal(owed, (await app.Month("2026-12")).Figures(repayment).Cents("neededCents"));
    }
}
