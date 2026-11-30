using System.Net;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Import;
using Budgeting.Api.Import.Ynab;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>Choosing a payment category through the import endpoints with the stub source (SPEC 4.11, "Choosing a payment category").</summary>
public class ImportPaymentChoiceApiTests
{
    private static object Body(ImportApp app, string? planHash = null, bool replaceAllocations = false, params (string Account, string Category)[] choices) => new
    {
        token = StubYnab.Token,
        planId = app.X.PlanId,
        planHash,
        replaceAllocations,
        paymentCategories = choices.Select(c => new { accountId = c.Account, categoryId = c.Category }).ToArray(),
    };

    private static readonly (string, string) LoanChoice = ("acct-car", "cat-car-repayments");

    private static async Task<JsonElement> ImportWithChoice(ImportApp app, params (string, string)[] choices)
    {
        var preview = await app.Api.Ok(app.Post("preview", Body(app, null, false, choices)));
        return await app.Api.Ok(app.Post("apply", Body(app, preview.Str("planHash"), false, choices)));
    }

    private static async Task<(Guid Loan, Guid Payment)> Loan(ImportApp app)
    {
        (Guid, Guid) found = default;
        await app.WithDbAsync(async db =>
        {
            var loan = await db.Set<Account>().SingleAsync(a => a.ExternalId == "acct-car");
            found = (loan.Id, loan.PaymentCategoryId!.Value);
        });
        return found;
    }

    [Fact]
    public async Task Apply_with_a_choice_puts_the_source_id_on_the_loans_payment_category_and_every_balance_is_equal()
    {
        using var app = new ImportApp();
        app.X = ImportPaymentChoiceTests.LoanAndCard();

        var preview = await app.Api.Ok(app.Post("preview", Body(app, null, false, LoanChoice)));
        var choices = preview.GetProperty("paymentChoices").EnumerateArray().ToList();
        Assert.Equal(2, choices.Count);
        Assert.Equal(("acct-car", "Car Loan", "loan", "cat-car-repayments"), (choices[0].Str("accountId"), choices[0].Str("accountName"), choices[0].Str("kind"), choices[0].Str("categoryId")));
        Assert.Equal(("acct-bluecard", "card", JsonValueKind.Null), (choices[1].Str("accountId"), choices[1].Str("kind"), choices[1].GetProperty("categoryId").ValueKind));
        var fund = preview.GetProperty("paymentCandidates").EnumerateArray().Single(c => c.Str("categoryId") == "cat-card-fund");
        Assert.Equal(("Card Fund", "Cards", true), (fund.Str("name"), fund.Str("groupName"), fund.GetProperty("hidden").GetBoolean()));

        var report = await app.Api.Ok(app.Post("apply", Body(app, preview.Str("planHash"), false, LoanChoice)));

        Assert.True(report.GetProperty("applied").GetBoolean());
        foreach (var balance in report.GetProperty("balances").EnumerateArray())
            Assert.Equal(balance.Cents("sourceCents"), balance.Cents("hereCents"));
        var (loan, payment) = await Loan(app);
        Assert.Equal(-2_000_000 + 120_000L, (await app.Api.Account(loan)).Cents("balanceCents"));
        await app.WithDbAsync(async db =>
        {
            var category = await db.Set<Category>().SingleAsync(c => c.Id == payment);
            Assert.Equal(("cat-car-repayments", CategoryKind.LoanPayment, false, "Car Loan"), (category.ExternalId, category.Kind, category.IsHidden, category.Name));
            Assert.False(await db.Set<Need>().AnyAsync(n => n.CategoryId == payment));
            Assert.False(await db.Set<CategoryGroup>().AnyAsync(g => g.ExternalId == "grp-loans"));
            Assert.Equal(-120_500, await db.Set<Transaction>().Where(t => t.CategoryId == payment).SumAsync(t => t.AmountCents));
            Assert.Equal(3, await db.Set<Transaction>().CountAsync(t => t.CategoryId == payment));
            Assert.Equal(120_000, await db.Set<Allocation>().Where(a => a.CategoryId == payment).SumAsync(a => a.AmountCents));
        });
    }

    [Fact]
    public async Task An_unchanged_rerun_with_nothing_sent_plans_no_writes_lists_nothing_and_offers_nothing()
    {
        using var app = new ImportApp();
        app.X = ImportPaymentChoiceTests.LoanAndCard();
        await ImportWithChoice(app, LoanChoice);

        var again = await app.PreviewOk();
        foreach (var kind in new[] { "accounts", "categoryGroups", "categories", "transactions", "allocations" })
            foreach (var what in new[] { "created", "updated", "deleted" })
                Assert.Equal(0, again.Count(kind, what));
        Assert.Empty(again.Items());
        Assert.Empty(again.GetProperty("paymentChoices").EnumerateArray());
        Assert.Empty(again.GetProperty("paymentCandidates").EnumerateArray());
    }

    [Fact]
    public async Task A_rerun_sending_another_choice_for_an_account_already_here_is_refused_and_changes_nothing()
    {
        using var app = new ImportApp();
        app.X = ImportPaymentChoiceTests.LoanAndCard();
        await ImportWithChoice(app, LoanChoice);
        var before = await app.DumpAsync();

        foreach (var choice in new[] { ("acct-car", "cat-rent"), ("acct-bluecard", "cat-spare"), ("acct-bluecard", "cat-car-repayments") })
        {
            await Refused(await app.Post("preview", Body(app, null, false, choice)));
            await Refused(await app.Post("apply", Body(app, "whatever", false, choice)));
        }
        Assert.Equal(before, await app.DumpAsync());
    }

    /// <summary>A refused choice: 400 with the fixed words and the code the client recovers on.</summary>
    private static async Task Refused(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, text);
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal((ImportPlanner.ChoiceRefused, ImportPlanner.ChoiceRefusedCode), (body.Str("detail"), body.Str("code")));
    }

    /// <summary>
    /// An Apply that landed but whose answer was lost: the client previews again with the same choices. They are already in
    /// effect, so they are accepted and change nothing: the plan and its hash are those of sending none.
    /// </summary>
    [Fact]
    public async Task A_choice_already_in_effect_after_an_apply_that_landed_is_accepted_and_changes_nothing()
    {
        using var app = new ImportApp();
        app.X = ImportPaymentChoiceTests.LoanAndCard();
        await ImportWithChoice(app, LoanChoice);
        var before = await app.DumpAsync();

        var none = await app.PreviewOk();
        var again = await app.Api.Ok(app.Post("preview", Body(app, null, false, LoanChoice)));
        Assert.Equal(none.Str("planHash"), again.Str("planHash"));
        foreach (var kind in new[] { "accounts", "categoryGroups", "categories", "transactions", "allocations" })
            Assert.Equal(0, again.Count(kind, "created"));
        Assert.Empty(again.Items());
        Assert.Empty(again.GetProperty("paymentChoices").EnumerateArray());
        await app.Api.Ok(app.Post("apply", Body(app, again.Str("planHash"), false, LoanChoice)));
        Assert.Equal(before, await app.DumpAsync());
    }

    /// <summary>An Apply that never landed: previewing again with the same choices still brings them across.</summary>
    [Fact]
    public async Task The_same_choices_sent_again_after_an_apply_that_did_not_land_still_apply()
    {
        using var app = new ImportApp();
        app.X = ImportPaymentChoiceTests.LoanAndCard();
        var first = await app.Api.Ok(app.Post("preview", Body(app, null, false, LoanChoice)));
        var again = await app.Api.Ok(app.Post("preview", Body(app, null, false, LoanChoice)));
        Assert.Equal(first.Str("planHash"), again.Str("planHash"));
        await app.Api.Ok(app.Post("apply", Body(app, again.Str("planHash"), false, LoanChoice)));
        var (_, payment) = await Loan(app);
        await app.WithDbAsync(async db => Assert.Equal("cat-car-repayments", (await db.Set<Category>().SingleAsync(c => c.Id == payment)).ExternalId));
    }

    [Fact]
    public async Task A_rerun_that_creates_a_new_loan_cannot_choose_a_category_already_here()
    {
        using var app = new ImportApp();
        app.X = ImportPaymentChoiceTests.LoanAndCard();
        await ImportWithChoice(app, LoanChoice);
        app.X.Account("Boat Loan", "personalLoan", id: "acct-boat");

        var offered = await app.PreviewOk();
        Assert.Equal(["acct-boat"], offered.GetProperty("paymentChoices").EnumerateArray().Select(c => c.Str("accountId")));
        Assert.DoesNotContain(offered.GetProperty("paymentCandidates").EnumerateArray(), c => c.Str("categoryId") is "cat-rent" or "cat-car-repayments");
        var before = await app.DumpAsync();
        foreach (var category in new[] { "cat-rent", "cat-car-repayments" })
            await Refused(await app.Post("preview", Body(app, null, false, ("acct-boat", category))));
        Assert.Equal(before, await app.DumpAsync());
    }

    [Fact]
    public async Task Entering_the_loans_terms_afterwards_makes_its_repayment_bill_on_the_chosen_category_and_the_history_settles_no_occurrence()
    {
        using var app = new ImportApp();
        app.X = ImportPaymentChoiceTests.LoanAndCard();
        await ImportWithChoice(app, LoanChoice);
        var (loan, payment) = await Loan(app);

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new
        {
            loan = new { rateBasisPoints = 590, repaymentCents = 60_000, frequency = "monthly", nextDue = "2026-10-12" },
        }));

        await app.WithDbAsync(async db =>
        {
            var bill = await db.Set<ScheduledItem>().SingleAsync(s => s.CategoryId == payment);
            Assert.Equal((ScheduledKind.Bill, 60_000L), (bill.Kind, bill.AmountCents));
            Assert.False(await db.Set<Transaction>().AnyAsync(t => t.ScheduledItemId == bill.Id));
        });
    }

    [Fact]
    public async Task An_apply_whose_choices_differ_from_the_previews_is_plan_changed_and_writes_nothing()
    {
        using var app = new ImportApp();
        app.X = ImportPaymentChoiceTests.LoanAndCard();
        var preview = await app.Api.Ok(app.Post("preview", Body(app, null, false, LoanChoice)));
        var before = await app.DumpAsync();

        foreach (var choices in new[] { Array.Empty<(string, string)>(), [("acct-car", "cat-rent")], [LoanChoice, ("acct-bluecard", "cat-card-fund")] })
        {
            var response = await app.Post("apply", Body(app, preview.Str("planHash"), false, choices));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal("plan-changed", body.Str("code"));
            var fresh = body.GetProperty("report").GetProperty("paymentChoices").EnumerateArray().First();
            Assert.Equal(choices.Length == 0 ? null : choices[0].Item2, fresh.Str("categoryId"));
        }
        Assert.Equal(before, await app.DumpAsync());
    }

    [Fact]
    public async Task A_rerun_replacing_allocations_adds_a_new_payment_category_of_the_loans_name_to_the_chosen_one()
    {
        using var app = new ImportApp();
        app.X = ImportPaymentChoiceTests.LoanAndCard();
        await ImportWithChoice(app, LoanChoice);
        var named = app.X.Category("grp-payments", "Car Loan", id: "cat-car-loan-named");
        app.X.Months.Single(m => m.Month == "2026-09-01").Categories!.Add(new YnabCategory { Id = named, Budgeted = 5_000 * 10, Deleted = false });

        var report = await app.ImportOk(replaceAllocations: true);

        var (_, payment) = await Loan(app);
        await app.WithDbAsync(async db =>
            Assert.Equal(65_000, (await db.Set<Allocation>().SingleAsync(a => a.CategoryId == payment && a.Month == 202609)).AmountCents));
        var item = Assert.Single(report.Items("allocation-categories-combined"));
        Assert.Equal("cat-car-loan-named,cat-car-repayments", item.Str("sourceId"));
        Assert.True(report.GetProperty("available").EnumerateArray().Count(l => l.Str("category") == "Car Loan") <= 1);
    }

    [Fact]
    public async Task A_choice_with_an_id_of_the_wrong_shape_or_no_ids_is_refused_before_any_request()
    {
        using var app = new ImportApp();
        app.X = ImportPaymentChoiceTests.LoanAndCard();
        foreach (var bad in new object[]
                 {
                     new[] { new { accountId = "acct car!", categoryId = "cat-rent" } },
                     new[] { new { accountId = "acct-car", categoryId = new string('a', 101) } },
                     new object?[] { null },
                     new[] { new { accountId = (string?)null, categoryId = "cat-rent" } },
                 })
        {
            var response = await app.Post("preview", new { token = StubYnab.Token, planId = app.X.PlanId, paymentCategories = bad });
            await Refused(response);
        }
        Assert.Empty(app.Stub.Requests);
    }

    [Fact]
    public async Task The_token_appears_in_no_log_line_response_or_table_when_choices_are_sent()
    {
        using var app = new ImportApp();
        app.X = ImportPaymentChoiceTests.LoanAndCard();
        var bodies = new List<string>();
        async Task Send(Task<HttpResponseMessage> request) => bodies.Add(await (await request).Content.ReadAsStringAsync());

        await Send(app.Post("preview", Body(app, null, false, ("acct-car", "cat rent!"))));
        await Send(app.Post("preview", Body(app, null, false, ("acct-everyday", "cat-rent"))));
        await Send(app.Post("apply", Body(app, "stale", false, LoanChoice)));
        var preview = await app.Api.Ok(app.Post("preview", Body(app, null, false, LoanChoice)));
        bodies.Add(preview.GetRawText());
        await Send(app.Post("apply", Body(app, preview.Str("planHash"), false, LoanChoice)));

        Assert.All(bodies, b => Assert.DoesNotContain(StubYnab.Token, b));
        Assert.DoesNotContain(StubYnab.Token, await app.DumpAsync());
        Assert.NotEmpty(app.Logs.Lines);
        Assert.DoesNotContain(StubYnab.Token, app.Logs.All);

        var request = new ImportRequest(StubYnab.Token, ExportBuilder.DefaultPlanId, "hash", true, [new PaymentCategoryChoice("acct-car", "cat-car-repayments")]);
        Assert.DoesNotContain(StubYnab.Token, request.ToString());
    }
}
