using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NeedRow = Budgeting.Api.Categories.Need;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// Merging one category into another (owner, 4 December 2026; docs/SPEC.md 4.9, "Merging a category"): every transaction,
/// split line and allocation that names the source moves to the target (allocations of one month add together), payees that
/// remember the source remember the target, the source's need moves or goes, and the source is deleted, in one serialisable
/// transaction and one save. The preview runs the same rules and saves nothing. Each test has its own database; today is
/// 10 December 2026. Every name and figure is invented.
/// </summary>
public class CategoryMergeTests
{
    private const string Today = "2026-12-10";

    private static readonly object BikeTerms = new { rateBasisPoints = 800, repaymentCents = 12_000, frequency = "monthly", nextDue = "2026-12-20" };

    private static Task<HttpResponseMessage> Merge(TestApi api, Guid source, object body) => api.Post($"/api/categories/{source}/merge", body);

    private static Task<HttpResponseMessage> Preview(TestApi api, Guid source, Guid? into) => api.Post($"/api/categories/{source}/merge/preview", new { intoId = into });

    private static async Task<(string? Code, string Detail)> RefusalAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {(int)status}, got {(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        return (body.TryGetProperty("code", out var c) ? c.GetString() : null, body.GetProperty("detail").GetString()!);
    }

    private static async Task<bool> ExistsAsync(FixedDateApp app, Guid id)
    {
        var exists = false;
        await app.WithDbAsync(async db => exists = await db.Set<Category>().IgnoreQueryFilters().AnyAsync(c => c.Id == id));
        return exists;
    }

    private static async Task<string> AllocationsAsync(FixedDateApp app, Guid id)
    {
        var text = "";
        await app.WithDbAsync(async db => text = string.Join(";", (await db.Set<Allocation>().AsNoTracking().Where(a => a.CategoryId == id).ToListAsync())
            .OrderBy(a => a.Month).Select(a => $"{a.Month}={a.AmountCents}")));
        return text;
    }

    private static async Task<Transaction> RowAsync(FixedDateApp app, Guid id)
    {
        Transaction? row = null;
        await app.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id));
        return row!;
    }

    private static async Task<(FixedDateApp App, Guid Cash, Guid Group, Guid Takeaway, Guid Dining)> HouseholdAsync(params IInterceptor[] interceptors)
    {
        var app = new FixedDateApp(Today, interceptors);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 200_000, asAt: "2026-10-01");
        var group = await app.Api.CreateGroup("Food");
        var takeaway = await app.Api.CreateCategory(group, "Takeaway");
        var dining = await app.Api.CreateCategory(group, "Dining out");
        return (app, cash, group, takeaway, dining);
    }

    [Fact]
    public async Task Every_transaction_split_line_and_allocation_moves_to_the_target_and_the_source_is_deleted()
    {
        var (app, cash, _, takeaway, dining) = await HouseholdAsync();
        using var _ = app;
        var other = await app.Api.Spending();
        var plain = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-04", amountCents = -2_000, payeeName = "Noodle Bar", categoryId = takeaway })).Id();
        var split = (await app.Api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-05", amountCents = -5_000, payeeName = "Market",
            splits = new object[] { new { categoryId = takeaway, amountCents = -3_000 }, new { categoryId = other, amountCents = -2_000 } },
        })).Id();
        var untouched = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-06", amountCents = -700, categoryId = other })).Id();
        await app.Allocate("2026-11", takeaway, 6_000);
        await app.Allocate("2026-11", dining, 1_000);
        await app.Allocate("2026-12", takeaway, 2_500);
        var untouchedRevision = (await RowAsync(app, untouched)).Revision;
        var unallocatedBefore = (await app.Month("2026-12")).Cents("unallocatedCents");

        var answer = await app.Api.Ok(Merge(app.Api, takeaway, new { intoId = dining }));

        Assert.Equal((2, 0), (answer.GetProperty("transactionCount").GetInt32(), answer.GetProperty("reconciledCount").GetInt32()));
        Assert.Equal(dining, (await RowAsync(app, plain)).CategoryId);
        Guid?[] lines = [];
        await app.WithDbAsync(async db => lines = await db.Set<Transaction>().Where(t => t.SplitParentId == split).OrderBy(t => t.AmountCents).Select(t => t.CategoryId).ToArrayAsync());
        Assert.Equal(new Guid?[] { dining, other }, lines);
        Assert.Equal("202611=7000;202612=2500", await AllocationsAsync(app, dining));
        Assert.False(await ExistsAsync(app, takeaway));
        // Nothing else was written, and Unallocated is as it was.
        Assert.Equal(untouchedRevision, (await RowAsync(app, untouched)).Revision);
        Assert.Equal(unallocatedBefore, (await app.Month("2026-12")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task The_preview_counts_what_would_move_and_saves_nothing()
    {
        var (app, cash, _, takeaway, dining) = await HouseholdAsync();
        using var _ = app;
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-04", amountCents = -2_000, categoryId = takeaway, cleared = true })).Id();
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -900, categoryId = takeaway });
        await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = 198_000, addBalancingTransaction = true }));
        await app.Allocate("2026-11", takeaway, 4_000);
        await app.Allocate("2027-01", takeaway, 100);
        await app.SetNeed(takeaway, "monthly", 5_000);

        var preview = await app.Api.Ok(Preview(app.Api, takeaway, dining));

        Assert.Equal(2, preview.GetProperty("transactionCount").GetInt32());
        Assert.Equal(1, preview.GetProperty("reconciledCount").GetInt32());
        Assert.Equal(2, preview.GetProperty("allocationMonths").GetInt32());
        Assert.Equal("moves", preview.Str("need"));
        Assert.True(await ExistsAsync(app, takeaway));
        Assert.Equal(takeaway, (await RowAsync(app, row)).CategoryId);
        Assert.Equal("202611=4000;202701=100", await AllocationsAsync(app, takeaway));
    }

    [Fact]
    public async Task Reconciled_rows_move_and_stay_reconciled_with_no_unlock()
    {
        var (app, cash, _, takeaway, dining) = await HouseholdAsync();
        using var _ = app;
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-04", amountCents = -2_000, categoryId = takeaway, cleared = true })).Id();
        await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = 198_000, addBalancingTransaction = true }));
        Assert.Equal(TransactionState.Reconciled, (await RowAsync(app, row)).State);

        await app.Api.Ok(Merge(app.Api, takeaway, new { intoId = dining }));

        var after = await RowAsync(app, row);
        Assert.Equal((dining, TransactionState.Reconciled), (after.CategoryId, after.State));
    }

    [Fact]
    public async Task Counts_that_differ_from_the_ones_the_person_was_asked_about_are_refused_with_merge_changed()
    {
        var (app, cash, _, takeaway, dining) = await HouseholdAsync();
        using var _ = app;
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-04", amountCents = -2_000, categoryId = takeaway });
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -900, categoryId = takeaway });

        var refused = await RefusalAsync(await Merge(app.Api, takeaway, new { intoId = dining, expectedTransactions = 1, expectedReconciled = 0 }), HttpStatusCode.Conflict);

        Assert.Equal(("merge_changed", "Takeaway changed since you were asked: 2 transactions now, none of them reconciled. Nothing was merged; ask again."), refused);
        Assert.True(await ExistsAsync(app, takeaway));
        var ok = await app.Api.Ok(Merge(app.Api, takeaway, new { intoId = dining, expectedTransactions = 2, expectedReconciled = 0 }));
        Assert.Equal(2, ok.GetProperty("transactionCount").GetInt32());
    }

    /// <summary>A Needs row stored before choices had to be words: kind 7, which no read shows (StoredShapes).</summary>
    private static async Task AddUnreadableNeedRowAsync(FixedDateApp app, Guid category)
    {
        await app.WithDbAsync(async db =>
        {
            db.Add(new NeedRow { CategoryId = category, Kind = NeedKind.Weekly, AmountCents = 9_900, Mode = Budgeting.Engine.Needs.NeedMode.TopUp });
            await db.SaveChangesAsync();
        });
        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE \"Needs\" SET \"Kind\" = {0} WHERE \"CategoryId\" = {1}", "7", category));
    }

    [Fact]
    public async Task A_sources_need_by_a_date_shown_beside_an_unreadable_need_row_moves_and_the_row_goes()
    {
        var (app, _, _, takeaway, dining) = await HouseholdAsync();
        using var _ = app;
        await app.MonthlyBill("Meal kit", takeaway, 3_000, 15, "2026-12-15");
        await AddUnreadableNeedRowAsync(app, takeaway);
        Assert.Equal("byDate", (await app.Api.Get($"/api/categories/{takeaway}/need")).Str("kind"));

        Assert.Equal("moves", (await app.Api.Ok(Preview(app.Api, takeaway, dining))).Str("need"));
        await app.Api.Ok(Merge(app.Api, takeaway, new { intoId = dining }));

        var moved = await app.Api.Get($"/api/categories/{dining}/need");
        Assert.Equal(("byDate", 3_000L, false), (moved.Str("kind"), moved.Cents("amountCents"), moved.GetProperty("unreadable").GetBoolean()));
        await app.WithDbAsync(async db =>
            Assert.False(await db.Set<NeedRow>().IgnoreQueryFilters().AnyAsync(n => n.CategoryId == takeaway || n.CategoryId == dining)));
    }

    [Fact]
    public async Task A_target_whose_only_need_row_cannot_be_read_takes_the_sources_need()
    {
        var (app, _, _, takeaway, dining) = await HouseholdAsync();
        using var _ = app;
        await app.SetNeed(takeaway, "weekly", 2_000);
        await AddUnreadableNeedRowAsync(app, dining);
        Assert.Equal("none", (await app.Api.Get($"/api/categories/{dining}/need")).Str("kind"));

        Assert.Equal("moves", (await app.Api.Ok(Preview(app.Api, takeaway, dining))).Str("need"));
        await app.Api.Ok(Merge(app.Api, takeaway, new { intoId = dining }));

        var moved = await app.Api.Get($"/api/categories/{dining}/need");
        Assert.Equal(("weekly", 2_000L, false), (moved.Str("kind"), moved.Cents("amountCents"), moved.GetProperty("unreadable").GetBoolean()));
    }

    [Fact]
    public async Task The_sources_need_moves_to_a_target_with_none_and_goes_when_the_target_has_its_own()
    {
        var (app, _, group, takeaway, dining) = await HouseholdAsync();
        using var _ = app;
        await app.SetNeed(takeaway, "weekly", 2_000);

        await app.Api.Ok(Merge(app.Api, takeaway, new { intoId = dining }));
        var moved = await app.Api.Get($"/api/categories/{dining}/need");
        Assert.Equal(("weekly", 2_000L), (moved.Str("kind"), moved.Cents("amountCents")));

        var snacks = await app.Api.CreateCategory(group, "Snacks");
        await app.MonthlyBill("Snack box", snacks, 3_000, 15, "2026-12-15");
        Assert.Equal("targetKeepsOwn", (await app.Api.Ok(Preview(app.Api, snacks, dining))).Str("need"));
        await app.Api.Ok(Merge(app.Api, snacks, new { intoId = dining }));

        var kept = await app.Api.Get($"/api/categories/{dining}/need");
        Assert.Equal(("weekly", 2_000L), (kept.Str("kind"), kept.Cents("amountCents")));
        await app.WithDbAsync(async db =>
        {
            Assert.False(await db.Set<ScheduledItem>().IgnoreQueryFilters().AnyAsync(s => s.CategoryId == snacks));
            Assert.Single(await db.Set<NeedRow>().Where(n => n.CategoryId == dining).ToListAsync());
        });
    }

    [Fact]
    public async Task A_need_by_a_date_moves_onto_a_loans_payment_category_with_none()
    {
        var (app, _, group, _, _) = await HouseholdAsync();
        using var _ = app;
        var loan = await app.Api.CreateAccount("Bike loan", group: "loan", openingCents: -300_000, asAt: "2026-12-01", loan: BikeTerms);
        var payment = (await app.Api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        // The loan's own repayment need removed, so its payment category holds none.
        await app.Api.Ok(app.Api.Put($"/api/categories/{payment}/need", new { kind = "none" }));
        var repayments = await app.Api.CreateCategory(group, "Bike repayments");
        var bill = await app.MonthlyBill("Bike", repayments, 12_000, 20, "2026-12-20");

        var preview = await app.Api.Ok(Preview(app.Api, repayments, payment));
        Assert.Equal("moves", preview.Str("need"));
        await app.Api.Ok(Merge(app.Api, repayments, new { intoId = payment }));

        Guid? category = null;
        await app.WithDbAsync(async db => category = await db.Set<ScheduledItem>().Where(s => s.Id == bill).Select(s => s.CategoryId).SingleAsync());
        Assert.Equal(payment, category);
    }

    [Fact]
    public async Task A_cards_payment_category_takes_no_need_so_the_sources_need_goes()
    {
        var (app, _, _, takeaway, _) = await HouseholdAsync();
        using var _ = app;
        var card = await app.Api.CreateAccount("Wren card", group: "credit");
        var payment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        await app.SetNeed(takeaway, "monthly", 2_000);

        Assert.Equal("targetTakesNone", (await app.Api.Ok(Preview(app.Api, takeaway, payment))).Str("need"));
        await app.Api.Ok(Merge(app.Api, takeaway, new { intoId = payment }));

        await app.WithDbAsync(async db => Assert.False(await db.Set<NeedRow>().IgnoreQueryFilters().AnyAsync(n => n.CategoryId == payment || n.CategoryId == takeaway)));
    }

    [Fact]
    public async Task Card_spending_cannot_move_into_a_payment_category_and_the_refusal_counts_the_rows_that_block_it()
    {
        var (app, cash, _, takeaway, _) = await HouseholdAsync();
        using var _ = app;
        var card = await app.Api.CreateAccount("Wren card", group: "credit");
        var payment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        await app.Api.CreateTransaction(new { accountId = card, date = "2026-11-04", amountCents = -2_000, categoryId = takeaway });
        await app.Api.CreateTransaction(new { accountId = card, date = "2026-11-05", amountCents = -1_000, categoryId = takeaway });
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-06", amountCents = -500, categoryId = takeaway });

        var refused = await RefusalAsync(await Merge(app.Api, takeaway, new { intoId = payment }), HttpStatusCode.Conflict);
        Assert.Equal((null, "2 transactions in Takeaway cannot move to Wren card: Wren card is a payment category. Spending on a card must use a normal category."), refused);
        Assert.Equal(refused, await RefusalAsync(await Preview(app.Api, takeaway, payment), HttpStatusCode.Conflict));
        Assert.True(await ExistsAsync(app, takeaway));
    }

    [Fact]
    public async Task A_loan_payment_moves_only_into_the_loans_own_payment_category()
    {
        var (app, cash, group, _, dining) = await HouseholdAsync();
        using var _ = app;
        var loan = await app.Api.CreateAccount("Bike loan", group: "loan", openingCents: -300_000, asAt: "2026-12-01", loan: BikeTerms);
        var payment = (await app.Api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        var repayments = await app.Api.CreateCategory(group, "Bike repayments");
        // A repayment stored on an ordinary category, as an import before payment categories could be chosen left it.
        var repayment = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-02", amountCents = -12_000, transferAccountId = loan, categoryId = payment })).Id();
        await app.WithDbAsync(async db =>
        {
            var leg = await db.Set<Transaction>().SingleAsync(t => t.Id == repayment);
            leg.CategoryId = repayments;
            await db.SaveChangesAsync();
        });

        var refused = await RefusalAsync(await Merge(app.Api, repayments, new { intoId = dining }), HttpStatusCode.Conflict);
        Assert.Equal((null, "1 transaction in Bike repayments cannot move to Dining out: " + TransactionShape.LoanPaymentRefusal), refused);

        await app.Api.Ok(Merge(app.Api, repayments, new { intoId = payment }));
        Assert.Equal(payment, (await RowAsync(app, repayment)).CategoryId);
    }

    [Fact]
    public async Task Refusals_before_anything_is_saved()
    {
        var (app, _, group, takeaway, dining) = await HouseholdAsync();
        using var _ = app;
        var drinks = await app.Api.CreateCategory(group, "Drinks");
        var coffee = await app.Api.CreateCategory(group, "Coffee", parentId: drinks);
        var card = await app.Api.CreateAccount("Wren card", group: "credit");
        var payment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        var unknown = Guid.NewGuid();

        Assert.Equal("intoId is required: the category to merge this one into.", await TestApi.Problem(await Merge(app.Api, takeaway, new { }), HttpStatusCode.BadRequest));
        Assert.Equal("A category cannot be merged into itself. Choose another category.", await TestApi.Problem(await Merge(app.Api, takeaway, new { intoId = takeaway }), HttpStatusCode.BadRequest));
        Assert.Equal($"There is no category with id {unknown}.", await TestApi.Problem(await Merge(app.Api, unknown, new { intoId = dining }), HttpStatusCode.NotFound));
        Assert.Equal($"There is no category with id {unknown}.", await TestApi.Problem(await Merge(app.Api, takeaway, new { intoId = unknown }), HttpStatusCode.NotFound));
        Assert.Equal("Drinks holds line items. Merge each of its line items on its own.", await TestApi.Problem(await Merge(app.Api, drinks, new { intoId = dining }), HttpStatusCode.Conflict));
        Assert.Equal("Drinks holds line items. Choose one of its line items instead.", await TestApi.Problem(await Merge(app.Api, takeaway, new { intoId = drinks }), HttpStatusCode.Conflict));
        Assert.Equal("Wren card is the payment category of Wren card, so it cannot be merged away while the account exists.",
            await TestApi.Problem(await Merge(app.Api, payment, new { intoId = dining }), HttpStatusCode.Conflict));
        await app.Api.Hide(dining);
        Assert.Equal("Dining out is hidden. Show it before merging into it.", await TestApi.Problem(await Merge(app.Api, takeaway, new { intoId = dining }), HttpStatusCode.Conflict));

        // A line item may be merged away, and a hidden one too; its category is a leaf again once it holds none.
        await app.Api.Hide(coffee);
        await app.Api.Ok(Merge(app.Api, coffee, new { intoId = takeaway }));
        Assert.False(await ExistsAsync(app, coffee));
        await app.Allocate("2026-12", drinks, 100);
    }

    [Fact]
    public async Task A_line_item_of_a_hidden_category_is_refused_as_a_target()
    {
        var (app, _, group, takeaway, _) = await HouseholdAsync();
        using var _ = app;
        var drinks = await app.Api.CreateCategory(group, "Drinks");
        var coffee = await app.Api.CreateCategory(group, "Coffee", parentId: drinks);
        await app.Api.Hide(drinks);

        Assert.Equal("Coffee is hidden. Show it before merging into it.", await TestApi.Problem(await Merge(app.Api, takeaway, new { intoId = coffee }), HttpStatusCode.Conflict));
        Assert.True(await ExistsAsync(app, takeaway));
    }

    [Fact]
    public async Task An_allocation_sum_beyond_the_largest_amount_is_refused_and_nothing_moves()
    {
        var (app, _, _, takeaway, dining) = await HouseholdAsync();
        using var _ = app;
        await app.Allocate("2026-12", takeaway, 600_000_000_000);
        await app.Allocate("2026-12", dining, 600_000_000_000);

        Assert.Equal("This would take an allocation beyond the largest amount the app can hold.",
            await TestApi.Problem(await Merge(app.Api, takeaway, new { intoId = dining }), HttpStatusCode.BadRequest));
        Assert.Equal("202612=600000000000", await AllocationsAsync(app, dining));
        Assert.True(await ExistsAsync(app, takeaway));
    }

    [Fact]
    public async Task The_target_is_written_with_the_items_version_it_was_read_with_so_a_line_item_gained_meanwhile_fails_the_save()
    {
        // The race itself runs only on Postgres (A_line_item_added_under_the_target_while_the_merge_runs...); here the hold is
        // seen in the statement the save sends: the target's row is written with the version it was read with, as both its new
        // value and its condition, so it changes nothing itself and fails if a line item raised it meanwhile.
        var commands = new CommandLog();
        var (app, _, _, takeaway, dining) = await HouseholdAsync(commands);
        using var _ = app;
        commands.Clear();

        await app.Api.Ok(Merge(app.Api, takeaway, new { intoId = dining }));

        var hold = Assert.Single(commands.Seen, c => c.Text.StartsWith("UPDATE \"Categories\" SET \"ItemsVersion\"", StringComparison.Ordinal)
            && System.Text.RegularExpressions.Regex.Match(c.Text, "WHERE \"Id\" = (@\\w+)") is { Success: true } id && string.Equals(c.Parameters[id.Groups[1].Value]?.ToString(), dining.ToString(), StringComparison.OrdinalIgnoreCase));
        var set = System.Text.RegularExpressions.Regex.Match(hold.Text, "SET \"ItemsVersion\" = (@\\w+)");
        var where = System.Text.RegularExpressions.Regex.Match(hold.Text[hold.Text.IndexOf("WHERE", StringComparison.Ordinal)..], "\"ItemsVersion\" = (@\\w+)");
        Assert.True(set.Success && where.Success, hold.Text);
        Assert.Equal(hold.Parameters[where.Groups[1].Value], hold.Parameters[set.Groups[1].Value]);
    }

    [Fact]
    public async Task Merging_a_line_item_away_raises_its_categorys_items_version()
    {
        var (app, _, group, _, dining) = await HouseholdAsync();
        using var _ = app;
        var drinks = await app.Api.CreateCategory(group, "Drinks");
        var coffee = await app.Api.CreateCategory(group, "Coffee", parentId: drinks);
        int Version(Category c) => c.ItemsVersion;
        var before = 0;
        await app.WithDbAsync(async db => before = Version(await db.Set<Category>().AsNoTracking().SingleAsync(c => c.Id == drinks)));

        await app.Api.Ok(Merge(app.Api, coffee, new { intoId = dining }));

        var after = 0;
        await app.WithDbAsync(async db => after = Version(await db.Set<Category>().AsNoTracking().SingleAsync(c => c.Id == drinks)));
        Assert.Equal(before + 1, after);
    }

    [Fact]
    public async Task The_targets_moves_list_shows_an_opening_line_in_a_month_with_no_rows_and_a_gap_in_a_month_with_some()
    {
        var (app, _, _, takeaway, dining) = await HouseholdAsync();
        using var _ = app;
        await app.Allocate("2027-01", takeaway, 700);
        await app.Allocate("2027-02", takeaway, 300);
        // Dining's own February allocation, set by hand, is a moves row there.
        await app.Allocate("2027-02", dining, -300);

        await app.Api.Ok(Merge(app.Api, takeaway, new { intoId = dining }));

        var january = (await app.Api.Get($"/api/budget/2027-01/categories/{dining}/moves")).GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(("opening", 0L, 700L), (Assert.Single(january).Str("line"), january[0].Cents("beforeCents"), january[0].Cents("afterCents")));
        var february = (await app.Api.Get($"/api/budget/2027-02/categories/{dining}/moves")).GetProperty("lines").EnumerateArray().ToList();
        // The allocation summed to zero (its row removed): the newest row's after figure (-300) is not the stored 0, so a gap.
        Assert.Equal(("gap", -300L, 0L), (february[0].Str("line"), february[0].Cents("beforeCents"), february[0].Cents("afterCents")));
        var march = (await app.Api.Get($"/api/budget/2027-03/categories/{dining}/moves")).GetProperty("lines").EnumerateArray().ToList();
        Assert.Empty(march);
    }

    [Fact]
    public async Task The_monthly_buffer_may_be_merged_away_and_its_flag_goes_with_it()
    {
        var (app, _, _, takeaway, dining) = await HouseholdAsync();
        using var _ = app;
        await app.Api.Ok(app.Api.Patch($"/api/categories/{takeaway}", new { isMonthlyBuffer = true }));

        await app.Api.Ok(Merge(app.Api, takeaway, new { intoId = dining }));

        await app.WithDbAsync(async db => Assert.False(await db.Set<Category>().AnyAsync(c => c.IsMonthlyBuffer)));
    }

    [Fact]
    public async Task One_save_in_one_serialisable_transaction()
    {
        var counter = new SaveCount();
        var levels = new Undo.TransactionLevels();
        var (app, cash, _, takeaway, dining) = await HouseholdAsync(counter, levels);
        using var _ = app;
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-04", amountCents = -2_000, categoryId = takeaway });
        await app.Allocate("2026-11", takeaway, 4_000);
        counter.Reset();
        levels.Clear();

        await app.Api.Ok(Merge(app.Api, takeaway, new { intoId = dining }));

        Assert.Equal(1, counter.Saves);
        Assert.Contains(System.Data.IsolationLevel.Serializable, levels.Seen);
    }

    [Fact]
    public async Task The_targets_moves_list_shows_the_merge_as_a_change_made_outside_it()
    {
        var (app, _, _, takeaway, dining) = await HouseholdAsync();
        using var _ = app;
        await app.Allocate("2026-12", dining, 1_000);
        await app.Allocate("2026-12", takeaway, 500);

        await app.Api.Ok(Merge(app.Api, takeaway, new { intoId = dining }));

        var lines = (await app.Api.Get($"/api/budget/2026-12/categories/{dining}/moves")).GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal("gap", lines[0].Str("line"));
        Assert.Equal((1_000L, 1_500L), (lines[0].Cents("beforeCents"), lines[0].Cents("afterCents")));
    }

    [Fact]
    public async Task An_undo_step_on_a_moved_row_or_the_sources_allocation_is_refused_afterwards()
    {
        using var app = new Undo.UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        Guid group = default;
        await app.WithDbAsync(async db => group = await db.Set<Category>().Where(c => c.Id == food).Select(c => c.GroupId).SingleAsync());
        var target = await app.Api.CreateCategory(group, $"Target {Guid.NewGuid():N}"[..14]);
        var created = await app.Api.Ok(app.Api.Post("/api/transactions", new { accountId = cash, date = "2026-11-04", amountCents = -2_000, categoryId = food }));
        var allocated = await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{food}", new { allocatedCents = 3_000 }));

        await app.Api.Ok(Merge(app.Api, food, new { intoId = target }));

        Assert.Equal(HttpStatusCode.Conflict, (await app.UndoResponse(Undo.UndoApp.StepOf(created))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await app.UndoResponse(Undo.UndoApp.StepOf(allocated))).StatusCode);
    }

    [Fact]
    public async Task Another_budgets_category_answers_as_one_that_does_not_exist()
    {
        var (app, _, _, takeaway, _) = await HouseholdAsync();
        using var _ = app;
        var otherBudget = await BudgetKit.CreateBudgetAsync(app.Api.Client, "Other house");
        var theirs = await app.Api.ForBudget(otherBudget).NewCategory("Theirs");

        Assert.Equal($"There is no category with id {theirs}.", await TestApi.Problem(await Merge(app.Api, takeaway, new { intoId = theirs }), HttpStatusCode.NotFound));
        Assert.Equal($"There is no category with id {theirs}.", await TestApi.Problem(await Preview(app.Api, takeaway, theirs), HttpStatusCode.NotFound));
    }

    /// <summary>A register write that gives a row the source between the merge's read and its save makes the merge fail with 409, never 500.</summary>
    [PostgresFact]
    public async Task A_row_given_the_source_while_the_merge_runs_makes_it_answer_409_and_leaves_everything_as_it_was()
    {
        TestApi? api = null;
        Guid cash = default, takeaway = default;
        HttpResponseMessage? raced = null;
        var hook = new SaveHook(db => db.ChangeTracker.Entries<Category>().Any(e => e.State == EntityState.Deleted),
            async () => raced = await api!.Post("/api/transactions", new { accountId = cash, date = "2026-11-08", amountCents = -100, categoryId = takeaway }));
        var (app, c, _, t, dining) = await HouseholdAsync(hook);
        using var _ = app;
        (api, cash, takeaway) = (app.Api, c, t);

        var response = await Merge(app.Api, takeaway, new { intoId = dining });

        Assert.True(hook.Ran);
        Assert.NotNull(raced);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.True(await ExistsAsync(app, takeaway));
    }

    [Fact]
    public void Only_the_merge_writes_a_category_alias()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Budgeting.sln"))) dir = dir.Parent;
        var writers = Directory.EnumerateFiles(Path.Combine(dir.FullName, "src", "Api"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && File.ReadAllText(f).Contains("new CategoryAlias", StringComparison.Ordinal))
            .Select(Path.GetFileName).ToList();
        Assert.Equal(["CategoryMerge.cs"], writers);
    }

    /// <summary>A line item added under the target between the merge's read and its save makes the merge answer 409, never 500.</summary>
    [PostgresFact]
    public async Task A_line_item_added_under_the_target_while_the_merge_runs_makes_it_answer_409_and_saves_nothing()
    {
        TestApi? api = null;
        Guid group = default, dining = default;
        HttpResponseMessage? raced = null;
        var hook = new SaveHook(db => db.ChangeTracker.Entries<Category>().Any(e => e.State == EntityState.Deleted),
            async () => raced = await api!.Post("/api/categories", new { groupId = group, parentId = dining, name = "Late suppers" }));
        var (app, _, g, takeaway, d) = await HouseholdAsync(hook);
        using var _ = app;
        (api, group, dining) = (app.Api, g, d);

        var response = await Merge(app.Api, takeaway, new { intoId = dining });

        Assert.True(hook.Ran);
        Assert.NotNull(raced);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.True(await ExistsAsync(app, takeaway));
    }

    /// <summary>Every command text the app sends.</summary>
    private sealed class CommandLog : DbCommandInterceptor
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(string Text, Dictionary<string, object?> Parameters)> _seen = new();

        public IReadOnlyList<(string Text, Dictionary<string, object?> Parameters)> Seen => [.. _seen];

        public void Clear() => _seen.Clear();

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(System.Data.Common.DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(System.Data.Common.DbCommand command, CommandEventData eventData, InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        private void Record(System.Data.Common.DbCommand command)
        {
            var parameters = command.Parameters.Cast<System.Data.Common.DbParameter>()
                .ToDictionary(p => p.ParameterName.StartsWith('@') ? p.ParameterName : "@" + p.ParameterName, p => p.Value is DBNull ? null : p.Value);
            foreach (var statement in command.CommandText.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) _seen.Enqueue((statement, parameters));
        }
    }

    private sealed class SaveCount : SaveChangesInterceptor
    {
        private int _saves;

        public int Saves => _saves;

        public void Reset() => Interlocked.Exchange(ref _saves, 0);

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _saves);
            return ValueTask.FromResult(result);
        }
    }
}
