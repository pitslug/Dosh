using System.Data.Common;
using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budget;
using Budgeting.Engine.Needs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// Savings (docs/SPEC.md 4.46; owner, 27 December 2026): a fourth priority, funded last, whose need is an amount each week,
/// fortnight or month always set aside, or none. All names and figures are invented.
/// </summary>
public class SavingsTests
{
    private const string Today = "2026-12-10";
    private const string ByDateWords = "Savings takes an amount each week, fortnight or month, not an amount by a date.";
    private const string TopUpWords = "Savings is always set aside, never topped up.";
    private const string OrdinaryWords = "Only an ordinary category can be savings.";

    private static Task<HttpResponseMessage> Put(FixedDateApp app, Guid id, object body) => app.Api.Put($"/api/categories/{id}/need", body);

    private static Task<HttpResponseMessage> Prioritise(FixedDateApp app, Guid id, string priority) => app.Api.Patch($"/api/categories/{id}", new { priority });

    private static async Task<(string Kind, long Cents, string Mode, string Priority)> Need(FixedDateApp app, Guid id)
    {
        var n = await app.Api.Get($"/api/categories/{id}/need");
        return (n.Str("kind")!, n.Cents("amountCents"), n.Str("mode")!, n.Str("priority")!);
    }

    private static object ByDate(string? priority = null) =>
        new { kind = "byDate", amountCents = 300_000, mode = "topUp", priority, byDate = new { repeat = "months", everyMonths = 12, nextDue = "2027-06-01", isActive = true } };

    private static async Task Refused(HttpResponseMessage answer, HttpStatusCode status, string words, string code)
    {
        Assert.Equal(words, await TestApi.Problem(answer, status));
        Assert.Equal(code, JsonDocument.Parse(await answer.Content.ReadAsStringAsync()).RootElement.Str("code"));
    }

    [Theory]
    [InlineData("weekly")]
    [InlineData("fortnightly")]
    [InlineData("monthly")]
    public async Task A_category_set_to_savings_sets_its_amount_aside_with_the_mode_left_out(string kind)
    {
        using var app = new FixedDateApp(Today);
        var rainy = await app.Category("Rainy day");

        await app.Api.Ok(Put(app, rainy, new { kind, amountCents = 20_000, priority = "savings" }));
        Assert.Equal((kind, 20_000, "setAside", "savings"), await Need(app, rainy));

        // The priority left out, the stored one decides the mode.
        await app.Api.Ok(Put(app, rainy, new { kind, amountCents = 25_000 }));
        Assert.Equal((kind, 25_000, "setAside", "savings"), await Need(app, rainy));

        // And any other priority tops up as before.
        await app.Api.Ok(Put(app, rainy, new { kind, amountCents = 25_000, priority = "flexible" }));
        Assert.Equal((kind, 25_000, "topUp", "flexible"), await Need(app, rainy));
    }

    [Fact]
    public async Task Savings_may_have_no_need()
    {
        using var app = new FixedDateApp(Today);
        var rainy = await app.Category("Rainy day");
        await app.Api.Ok(Put(app, rainy, new { kind = "none", priority = "savings" }));
        Assert.Equal(("none", 0, "topUp", "savings"), await Need(app, rainy));
    }

    [Fact]
    public async Task The_need_window_refuses_a_need_savings_does_not_take_and_saves_nothing()
    {
        using var app = new FixedDateApp(Today);
        var rainy = await app.Category("Rainy day");
        await app.SetNeed(rainy, "monthly", 5_000);

        await Refused(await Put(app, rainy, ByDate("savings")), HttpStatusCode.BadRequest, ByDateWords, "need_invalid");
        await Refused(await Put(app, rainy, new { kind = "monthly", amountCents = 9_000, mode = "topUp", priority = "savings" }), HttpStatusCode.BadRequest, TopUpWords, "need_invalid");
        await Refused(await app.Api.Post($"/api/categories/{rainy}/need/preview", ByDate("savings")), HttpStatusCode.BadRequest, ByDateWords, "need_invalid");
        Assert.Equal(("monthly", 5_000, "topUp", "important"), await Need(app, rainy));

        // Judged on the stored priority when none is sent.
        await app.Api.Ok(Put(app, rainy, new { kind = "monthly", amountCents = 5_000, priority = "savings" }));
        await Refused(await Put(app, rainy, ByDate()), HttpStatusCode.BadRequest, ByDateWords, "need_invalid");
        await Refused(await Put(app, rainy, new { kind = "monthly", amountCents = 9_000, mode = "topUp" }), HttpStatusCode.BadRequest, TopUpWords, "need_invalid");
        Assert.Equal(("monthly", 5_000, "setAside", "savings"), await Need(app, rainy));
        // And a write that takes it off savings in the same save is judged on what it leaves.
        await app.Api.Ok(Put(app, rainy, ByDate("important")));
        Assert.Equal(("byDate", 300_000, "topUp", "important"), await Need(app, rainy));
    }

    [Fact]
    public async Task A_priority_change_to_savings_is_judged_on_the_stored_need()
    {
        using var app = new FixedDateApp(Today);
        var rainy = await app.Category("Rainy day");
        await app.Api.Ok(Prioritise(app, rainy, "savings"));
        await app.Api.Ok(Prioritise(app, rainy, "important"));

        await app.SetNeed(rainy, "monthly", 5_000);
        await Refused(await Prioritise(app, rainy, "savings"), HttpStatusCode.Conflict, TopUpWords, "savings_need");
        await app.Api.Ok(Put(app, rainy, ByDate()));
        await Refused(await Prioritise(app, rainy, "savings"), HttpStatusCode.Conflict, ByDateWords, "savings_need");
        Assert.Equal("important", (await Need(app, rainy)).Priority);

        await app.Api.Ok(Put(app, rainy, new { kind = "weekly", amountCents = 5_000, mode = "setAside" }));
        await app.Api.Ok(Prioritise(app, rainy, "savings"));
        Assert.Equal(("weekly", 5_000, "setAside", "savings"), await Need(app, rainy));
    }

    [Fact]
    public async Task A_cards_or_loans_payment_category_is_never_savings()
    {
        using var app = new FixedDateApp(Today);
        var loan = await app.Api.CreateAccount("Car loan", group: "loan", openingCents: -2_000_000,
            loan: new { rateBasisPoints = 700, repaymentCents = 50_000, frequency = "monthly", nextDue = "2026-12-15" });
        var card = await app.Api.CreateAccount("Card", group: "credit");
        foreach (var account in new[] { loan, card })
        {
            var payment = (await app.Api.Account(account)).GetProperty("paymentCategoryId").GetGuid();
            await Refused(await Prioritise(app, payment, "savings"), HttpStatusCode.Conflict, OrdinaryWords, "savings_need");
            await Refused(await Put(app, payment, new { kind = "none", priority = "savings" }), HttpStatusCode.BadRequest, OrdinaryWords, "need_invalid");
        }
    }

    [Fact]
    public async Task No_scheduled_item_puts_a_need_by_a_date_on_savings()
    {
        using var app = new FixedDateApp(Today);
        var rainy = await app.Category("Rainy day");
        var rego = await app.Category("Car registration");
        await app.Api.Ok(Prioritise(app, rainy, "savings"));
        object Bill(Guid category) => new
        {
            kind = "bill", name = "Rego", amountCents = 78_000, categoryId = category, startDate = "2027-05-03",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 3 },
        };

        await Refused(await app.Api.Post("/api/scheduled-items", Bill(rainy)), HttpStatusCode.Conflict, ByDateWords, "savings_need");
        var item = (await app.CreateScheduled(Bill(rego))).Id();
        await Refused(await app.Api.Patch($"/api/scheduled-items/{item}", new { categoryId = rainy }), HttpStatusCode.Conflict, ByDateWords, "savings_need");
        Assert.Equal("none", (await Need(app, rainy)).Kind);
        Assert.Equal("byDate", (await Need(app, rego)).Kind);
    }

    [Theory]
    [InlineData("monthly", "setAside", "moves")]
    [InlineData("monthly", "topUp", "targetIsSavings")]
    [InlineData("byDate", "topUp", "targetIsSavings")]
    public async Task A_merge_into_savings_moves_only_a_need_set_aside(string kind, string mode, string outcome)
    {
        using var app = new FixedDateApp(Today);
        var rainy = await app.Category("Rainy day");
        var holiday = await app.Category("Holiday");
        await app.Api.Ok(Prioritise(app, rainy, "savings"));
        await app.Api.Ok(Put(app, holiday, kind == "byDate" ? ByDate() : new { kind, amountCents = 4_000, mode }));

        var preview = await app.Api.Ok(app.Api.Post($"/api/categories/{holiday}/merge/preview", new { intoId = rainy }));
        Assert.Equal(outcome, preview.Str("need"));
        await app.Api.Ok(app.Api.Post($"/api/categories/{holiday}/merge", new { intoId = rainy }));
        Assert.Equal(outcome == "moves" ? ("monthly", 4_000, "setAside", "savings") : ("none", 0, "topUp", "savings"), await Need(app, rainy));
        Assert.Empty(await CategoryNeedTests.BillsAsync(app, rainy));
    }

    [Fact]
    public async Task Savings_merged_into_spending_brings_its_need_and_leaves_the_targets_priority()
    {
        using var app = new FixedDateApp(Today);
        var rainy = await app.Category("Rainy day");
        var holiday = await app.Category("Holiday");
        await app.Api.Ok(Put(app, rainy, new { kind = "monthly", amountCents = 4_000, priority = "savings" }));
        await app.Api.Ok(app.Api.Post($"/api/categories/{rainy}/merge", new { intoId = holiday }));
        Assert.Equal(("monthly", 4_000, "setAside", "important"), await Need(app, holiday));
    }

    [Fact]
    public async Task Savings_is_funded_after_flexible_from_unallocated_and_until_next_pay()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 30_000, asAt: "2026-12-01");
        var pay = new
        {
            kind = "pay", name = "Pay", amountCents = 200_000, startDate = "2027-01-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 1 },
        };
        await app.CreateScheduled(pay);
        // Display order is the reverse of the funding order.
        var rainy = await app.Category("Rainy day");
        var streaming = await app.Category("Streaming");
        await app.Api.Ok(Put(app, rainy, new { kind = "monthly", amountCents = 20_000, priority = "savings" }));
        await app.Api.Ok(Put(app, streaming, new { kind = "monthly", amountCents = 20_000, priority = "flexible" }));

        foreach (var route in new[] { "fund-underfunded", "fund-until-pay" })
        {
            var answer = await app.Api.Ok(app.Api.Post($"/api/budget/2026-12/{route}", new { }));
            var funded = answer.GetProperty("funded").EnumerateArray().Select(f => (f.GetProperty("categoryId").GetGuid(), f.Cents("amountCents"))).ToList();
            Assert.Equal([(streaming, 20_000L), (rainy, 10_000L)], funded);
            foreach (var c in new[] { streaming, rainy }) await app.Allocate("2026-12", c, 0);
        }
    }

    [Fact]
    public async Task A_priority_change_reads_and_saves_in_one_serialisable_transaction()
    {
        var levels = new Isolation();
        using var app = new FixedDateApp(Today, levels);
        var rainy = await app.Category("Rainy day");
        levels.Asked.Clear();
        await app.Api.Ok(Prioritise(app, rainy, "savings"));
        Assert.Contains(System.Data.IsolationLevel.Serializable, levels.Asked);
    }

    [Fact]
    public async Task A_new_budget_from_another_keeps_its_savings()
    {
        using var app = new FixedDateApp(Today);
        var rainy = await app.Category("Rainy day");
        await app.Api.Ok(Put(app, rainy, new { kind = "fortnightly", amountCents = 4_000, priority = "savings" }));
        var source = (await app.Month("2026-12")).GetProperty("budgetId").GetGuid();
        var made = (await app.Api.Ok(app.Api.Post("/api/budgets", new { name = "Next year", from = new { budgetId = source, categories = true, payees = false } }))).GetProperty("id").GetGuid();
        await app.WithDbAsync(async db =>
        {
            var copy = await db.Set<Category>().SingleAsync(c => c.Name == "Rainy day");
            Assert.Equal(CategoryPriority.Savings, copy.Priority);
            Assert.Equal(NeedMode.SetAside, (await db.Set<Budgeting.Api.Categories.Need>().SingleAsync(n => n.CategoryId == copy.Id)).Mode);
        }, made);
    }

    [Fact]
    public async Task A_copy_leaves_out_a_need_savings_does_not_take_as_only_hand_made_data_can_hold()
    {
        using var app = new FixedDateApp(Today);
        var (topUp, byDate) = (await app.Category("Topped up"), await app.Category("By a date"));
        await app.Api.Ok(Put(app, topUp, new { kind = "monthly", amountCents = 4_000, mode = "topUp" }));
        await app.Api.Ok(Put(app, byDate, ByDate()));
        await app.WithDbAsync(async db =>
        {
            foreach (var c in await db.Set<Category>().Where(c => c.Id == topUp || c.Id == byDate).ToListAsync()) c.Priority = CategoryPriority.Savings;
            await db.SaveChangesAsync();
        });
        var source = (await app.Month("2026-12")).GetProperty("budgetId").GetGuid();
        var made = (await app.Api.Ok(app.Api.Post("/api/budgets", new { name = "Next year", from = new { budgetId = source, categories = true, payees = false } }))).GetProperty("id").GetGuid();
        await app.WithDbAsync(async db =>
        {
            Assert.Equal(2, await db.Set<Category>().CountAsync(c => c.Priority == CategoryPriority.Savings));
            Assert.Empty(await db.Set<Budgeting.Api.Categories.Need>().ToListAsync());
            Assert.Empty(await db.Set<Budgeting.Api.Scheduled.ScheduledItem>().ToListAsync());
        }, made);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_line_item_added_to_savings_is_savings_and_what_goes_in_it_is_saved(bool naming)
    {
        using var app = new FixedDateApp(Today);
        var group = await app.Api.CreateGroup("Later");
        var rainy = await app.Api.CreateCategory(group, "Rainy day");
        await app.Api.Ok(Put(app, rainy, new { kind = "none", priority = "savings" }));
        if (naming) await app.Allocate("2026-12", rainy, 5_000);
        var item = (await app.Api.Ok(app.Api.Post("/api/categories", new { groupId = group, parentId = rainy, name = "Car fund", holdExistingAs = naming ? "General" : null }))).Id();
        await app.Allocate("2026-12", item, 20_000);
        Assert.Equal("savings", (await Need(app, item)).Priority);
        Assert.Equal(naming ? 25_000 : 20_000, (await app.Month("2026-12")).GetProperty("wholeBudget").GetProperty("save").Cents("monthCents"));
        // Under a spending category it is Important, as any new one is.
        var car = await app.Api.CreateCategory(group, "Car");
        await app.Api.Ok(Prioritise(app, car, "critical"));
        Assert.Equal("important", (await Need(app, (await app.Api.Ok(app.Api.Post("/api/categories", new { groupId = group, parentId = car, name = "Fuel" }))).Id())).Priority);
    }

    [Theory]
    [InlineData("Savings", CategoryPriority.Savings)]
    [InlineData("critical", CategoryPriority.Critical)]
    [InlineData("SomethingLater", CategoryPriority.Important)]
    [InlineData("-1", CategoryPriority.Important)]
    public void A_stored_priority_this_version_does_not_know_reads_as_important(string stored, CategoryPriority read) =>
        Assert.Equal(read, CategoryPriorities.Read(stored));

    private sealed class Isolation : DbTransactionInterceptor
    {
        public List<System.Data.IsolationLevel> Asked { get; } = [];

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            Asked.Add(eventData.IsolationLevel);
            return base.TransactionStartingAsync(connection, eventData, result, cancellationToken);
        }
    }
}
