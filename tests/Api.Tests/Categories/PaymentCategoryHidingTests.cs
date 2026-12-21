using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budget;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// A card's or loan's payment category may be hidden while its account is closed (owner, 1 December 2026): closing hides
/// it, reopening shows it, and by hand it may be hidden or shown only while the account is closed and only while it holds
/// nothing this month. Deleting stays refused while the account exists. Every name and figure is invented.
/// </summary>
public class PaymentCategoryHidingTests
{
    private static readonly object LoanTerms = new { rateBasisPoints = 650, repaymentCents = 45000, frequency = "monthly", nextDue = "2026-12-20" };

    private static async Task<(Guid Account, Guid Category)> NewDebt(FixedDateApp app, string name, string group, long openingCents = 0)
    {
        var account = await app.Api.CreateAccount(name, group: group, openingCents: openingCents, asAt: "2026-11-01", loan: group == "loan" ? LoanTerms : null);
        return (account, (await app.Api.Account(account)).GetProperty("paymentCategoryId").GetGuid());
    }

    private static async Task<bool> IsHidden(FixedDateApp app, Guid category) =>
        (await app.Api.Get("/api/categories")).EnumerateArray()
            .SelectMany(g => g.GetProperty("categories").EnumerateArray())
            .Single(c => c.Id() == category).GetProperty("isHidden").GetBoolean();

    private static Task<JsonElement> Close(FixedDateApp app, Guid account) => app.Api.Ok(app.Api.Post($"/api/accounts/{account}/close", null));

    private static Task<JsonElement> Reopen(FixedDateApp app, Guid account) => app.Api.Ok(app.Api.Post($"/api/accounts/{account}/reopen", null));

    /// <summary>Hides with Hide, the one way (owner, 21 December 2026), or shows again with the PATCH.</summary>
    private static Task<HttpResponseMessage> SetHidden(FixedDateApp app, Guid category, bool hidden) =>
        hidden ? app.Api.Post("/api/budget/2026-12/hide", new { categoryId = category }) : app.Api.Patch($"/api/categories/{category}", new { isHidden = false });

    [Theory]
    [InlineData("credit", "Wattle card")]
    [InlineData("loan", "Caravan loan")]
    public async Task Closing_a_card_or_loan_hides_its_payment_category_and_reopening_shows_it(string group, string name)
    {
        using var app = new FixedDateApp("2026-12-05");
        var (account, category) = await NewDebt(app, name, group);
        Assert.False(await IsHidden(app, category));

        await Close(app, account);
        Assert.True(await IsHidden(app, category));

        await Reopen(app, account);
        Assert.False(await IsHidden(app, category));
    }

    [Theory]
    [InlineData("credit", "Old jar card")]
    [InlineData("loan", "Old jar loan")]
    public async Task A_closed_account_changed_into_a_card_or_loan_gets_its_payment_category_hidden_and_reopening_shows_it(string group, string name)
    {
        using var app = new FixedDateApp("2026-12-05");
        var account = await app.Api.CreateAccount(name, asAt: "2026-11-01");
        await Close(app, account);

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{account}", new { group, loan = group == "loan" ? LoanTerms : null }));

        var category = (await app.Api.Account(account)).GetProperty("paymentCategoryId").GetGuid();
        Assert.True(await IsHidden(app, category));
        await Reopen(app, account);
        Assert.False(await IsHidden(app, category));
    }

    [Fact]
    public async Task An_open_account_changed_into_a_card_gets_its_payment_category_shown()
    {
        using var app = new FixedDateApp("2026-12-05");
        var account = await app.Api.CreateAccount("New jar card", asAt: "2026-11-01");

        await app.Api.Ok(app.Api.Patch($"/api/accounts/{account}", new { group = "credit" }));

        Assert.False(await IsHidden(app, (await app.Api.Account(account)).GetProperty("paymentCategoryId").GetGuid()));
    }

    [Fact]
    public async Task A_repeated_close_changes_nothing_and_does_not_hide_again_what_the_owner_showed_by_hand()
    {
        using var app = new FixedDateApp("2026-12-05");
        var (account, category) = await NewDebt(app, "Banksia card", "credit");
        await Close(app, account);
        await app.Api.Ok(SetHidden(app, category, false));

        await Close(app, account);

        Assert.False(await IsHidden(app, category));
        Assert.True((await app.Api.Account(account)).GetProperty("isClosed").GetBoolean());
    }

    [Fact]
    public async Task A_repeated_reopen_changes_nothing_and_does_not_show_a_category_already_hidden()
    {
        using var app = new FixedDateApp("2026-12-05");
        var (account, category) = await NewDebt(app, "Grevillea loan", "loan");
        // A state only data from before this rule can have: an open loan's payment category hidden.
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Category>().SingleAsync(c => c.Id == category)).IsHidden = true;
            await db.SaveChangesAsync();
        });

        await Reopen(app, account);

        Assert.True(await IsHidden(app, category));
    }

    [Fact]
    public async Task Hiding_by_hand_is_refused_while_the_account_is_open_with_words_that_say_what_to_do()
    {
        using var app = new FixedDateApp("2026-12-05");
        var (account, category) = await NewDebt(app, "Boronia loan", "loan");
        // The category keeps its own name when renamed, so the words name both.
        await app.Api.Ok(app.Api.Patch($"/api/categories/{category}", new { name = "Boronia repayments" }));

        var detail = await TestApi.Problem(await SetHidden(app, category, true), HttpStatusCode.Conflict);

        Assert.Equal("Boronia repayments is the payment category of Boronia loan. Close the account to hide it.", detail);
        Assert.False(await IsHidden(app, category));
        Assert.False((await app.Api.Account(account)).GetProperty("isClosed").GetBoolean());
    }

    [Theory]
    [InlineData("credit", "Kurrajong card")]
    [InlineData("loan", "Jarrah loan")]
    public async Task Hiding_and_showing_by_hand_is_allowed_while_the_account_is_closed(string group, string name)
    {
        using var app = new FixedDateApp("2026-12-05");
        var (account, category) = await NewDebt(app, name, group);
        await Close(app, account);

        var shown = await app.Api.Ok(SetHidden(app, category, false));
        Assert.False(shown.GetProperty("isHidden").GetBoolean());
        var hidden = await app.Api.Ok(SetHidden(app, category, true));
        Assert.Equal((0, 0), (hidden.Cents("returnedCents"), hidden.Cents("laterCents")));
        Assert.True(await IsHidden(app, category));
    }

    [Fact]
    public async Task Deleting_a_payment_category_is_refused_whether_its_account_is_open_or_closed()
    {
        using var app = new FixedDateApp("2026-12-05");
        var (account, category) = await NewDebt(app, "Mallee loan", "loan");

        await TestApi.Problem(await app.Api.Delete($"/api/categories/{category}"), HttpStatusCode.Conflict);
        await Close(app, account);
        var detail = await TestApi.Problem(await app.Api.Delete($"/api/categories/{category}"), HttpStatusCode.Conflict);

        Assert.Equal("Mallee loan is the payment category of an account, so it cannot be deleted while the account exists.", detail);
        Assert.True(await IsHidden(app, category));
    }

    [Fact]
    public async Task Closing_leaves_a_payment_category_that_holds_money_this_month_visible_and_hiding_it_by_hand_is_refused()
    {
        using var app = new FixedDateApp("2026-12-05");
        await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-11-01");
        var (account, category) = await NewDebt(app, "Saltbush card", "credit");
        await app.Allocate("2026-12", category, 5000);

        await Close(app, account);

        Assert.True((await app.Api.Account(account)).GetProperty("isClosed").GetBoolean());
        Assert.False(await IsHidden(app, category));
        var detail = await TestApi.Problem(await SetHidden(app, category, true), HttpStatusCode.Conflict);
        Assert.Equal("Saltbush card has $50.00 available this month. Move it to another category before hiding it.", detail);
        Assert.False(await IsHidden(app, category));

        // Once the money is moved out it may be hidden.
        await app.Allocate("2026-12", category, 0);
        await app.Api.Ok(SetHidden(app, category, true));
        Assert.True(await IsHidden(app, category));
    }

    [Fact]
    public async Task Money_allocated_to_a_later_month_keeps_the_payment_category_shown_on_close_and_refuses_a_hide_naming_that_month()
    {
        using var app = new FixedDateApp("2026-12-05");
        await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-11-01");
        var (account, category) = await NewDebt(app, "Quandong card", "credit");
        await app.Allocate("2027-01", category, 5000);
        Assert.Equal(0, (await app.Month("2026-12")).Figures(category).Cents("availableCents"));

        await Close(app, account);

        Assert.False(await IsHidden(app, category));
        var detail = await TestApi.Problem(await SetHidden(app, category, true), HttpStatusCode.Conflict);
        Assert.Equal("Quandong card has $50.00 available in January 2027. Move it to another category before hiding it.", detail);
        Assert.False(await IsHidden(app, category));
    }

    [Fact]
    public async Task A_payment_category_overspent_this_month_cannot_be_hidden_by_hand()
    {
        using var app = new FixedDateApp("2026-12-05");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-11-01");
        var (card, category) = await NewDebt(app, "Lilly pilly card", "credit");
        // Unfunded spending on the card moves no money; paying the card from cash then overspends its payment category.
        await app.Api.CreateTransaction(new { accountId = card, date = "2026-12-02", amountCents = -3000L, categoryId = await app.Api.Spending() });
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-03", amountCents = -3000L, transferAccountId = card });
        Assert.Equal(-3000, (await app.Month("2026-12")).Figures(category).Cents("availableCents"));

        await Close(app, card);

        Assert.False(await IsHidden(app, category));
        var detail = await TestApi.Problem(await SetHidden(app, category, true), HttpStatusCode.Conflict);
        Assert.Equal("Lilly pilly card is overspent by $30.00 this month. Cover it before hiding it.", detail);
    }

    [Fact]
    public async Task Hiding_a_paid_off_loans_category_changes_no_budget_total()
    {
        using var app = new FixedDateApp("2026-12-05");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-11-01");
        var (loan, repayment) = await NewDebt(app, "Ute loan", "loan", openingCents: -45000);
        await app.Allocate("2026-12", repayment, 45000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-02", amountCents = -45000L, transferAccountId = loan, categoryId = repayment });
        await Close(app, loan);
        // Closing also switches the repayment's need off; the hide alone is compared, shown then hidden by hand.
        await app.Api.Ok(SetHidden(app, repayment, false));
        var before = await app.Month("2026-12");
        Assert.NotEqual(0, before.Figures(repayment).Cents("allocatedCents"));
        Assert.NotEqual(0, before.Figures(repayment).Cents("activityCents"));

        await app.Api.Ok(SetHidden(app, repayment, true));

        var after = await app.Month("2026-12");
        Assert.True(after.CategoryIn(repayment).GetProperty("isHidden").GetBoolean());
        Assert.False(before.CategoryIn(repayment).GetProperty("isHidden").GetBoolean());
        foreach (var field in new[] { "unallocatedCents", "incomeCents", "futureDrawCents", "cashOverspentCents", "uncategorisedCents" })
            Assert.Equal(before.Cents(field), after.Cents(field));
        // Every other group's figures are the same. A group's heading adds up only what is shown in it (owner, 4 December
        // 2026), so the repayment's group loses exactly the repayment's own figures; its Available, the money, was zero.
        var group = after.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("categories").EnumerateArray().Any(c => c.Id() == repayment)).Str("name")!;
        Assert.Equal(Groups(before).Where(g => !g.StartsWith(group + " ", StringComparison.Ordinal)), Groups(after).Where(g => !g.StartsWith(group + " ", StringComparison.Ordinal)));
        var (was, now) = (Totals(before, group), Totals(after, group));
        Assert.Equal(0, before.Figures(repayment).Cents("availableCents"));
        foreach (var field in new[] { "allocatedCents", "activityCents", "availableCents" })
            Assert.Equal(was.Cents(field) - before.Figures(repayment).Cents(field), now.Cents(field));
        Assert.Equal(before.Figures(repayment).GetRawText(), after.Figures(repayment).GetRawText());
    }

    private static JsonElement Totals(JsonElement month, string group) =>
        month.GetProperty("groups").EnumerateArray().Single(g => g.Str("name") == group).GetProperty("totals");

    private static List<string> Groups(JsonElement month) =>
        month.GetProperty("groups").EnumerateArray().Select(g => g.Str("name") + " " + g.GetProperty("totals").GetRawText()).ToList();
}
