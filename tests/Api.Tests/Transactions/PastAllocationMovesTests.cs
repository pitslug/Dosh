using System.Data;
using System.Net;
using System.Text;
using System.Text.Json;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// Past months' allocations follow a category change (owner, 5 December 2026; docs/SPEC.md 4.4 "Moving the allocations too").
/// A category change on rows dated before this month, sent with <c>moveAllocations: true</c>, moves per past month an allocation
/// equal to the spending moved, from the old category to the new one, in the same serialisable write, one save and one undo step
/// holding the rows and the allocations. The preview (<c>.../allocation-moves</c>) runs the write's code and saves nothing.
/// Today is 20 November 2026 (<see cref="UndoApp"/>), so October is a past month.
/// </summary>
public class PastAllocationMovesTests
{
    private sealed record Household(Guid Cash, Guid Groceries, Guid Dining);

    private static async Task<Household> HouseholdAsync(UndoApp app)
    {
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 0, asAt: "2026-09-01");
        var groceries = await app.Api.NewCategory("Groceries");
        var dining = await app.Api.NewCategory("Dining out");
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-09-02", amountCents = 200_000, isIncome = true, cleared = true });
        await Put(app, "2026-09", groceries, 10_000);
        await Put(app, "2026-10", groceries, 30_000);
        await Put(app, "2026-10", dining, 5_000);
        return new Household(cash, groceries, dining);
    }

    private static Task<JsonElement> Put(UndoApp app, string month, Guid category, long cents) =>
        app.Api.Ok(app.Api.Put($"/api/budget/{month}/categories/{category}", new { allocatedCents = cents }));

    private static async Task<Guid> Spend(UndoApp app, Guid account, string date, long cents, Guid category) =>
        (await app.Api.CreateTransaction(new { accountId = account, date, amountCents = -cents, categoryId = category, cleared = true })).Id();

    /// <summary>
    /// What a past month shows that a category change with its allocations must keep: Unallocated, cash overspending and every
    /// category's Available, for each month given.
    /// </summary>
    private static async Task<string> FiguresAsync(UndoApp app, params string[] months)
    {
        var text = new StringBuilder();
        foreach (var month in months)
        {
            var read = await app.Api.Get($"/api/budget/{month}");
            text.AppendLine($"{month} U={read.Cents("unallocatedCents")} O={read.Cents("cashOverspentCents")}");
            foreach (var c in read.GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray()))
                text.AppendLine($"  {c.Str("name")} {c.GetProperty("figures").Cents("availableCents")}");
        }
        return text.ToString();
    }

    private static async Task<long> AllocatedAsync(UndoApp app, int month, Guid category)
    {
        long cents = 0;
        await app.WithDbAsync(async db => cents = await db.Set<Allocation>().Where(a => a.Month == month && a.CategoryId == category).SumAsync(a => a.AmountCents));
        return cents;
    }

    private static async Task<Guid?> CategoryOfAsync(UndoApp app, Guid id) => (await app.RowAsync(id))!.CategoryId;

    // ---- One row ----

    [Fact]
    public async Task Yes_on_one_past_row_moves_the_spending_s_allocation_and_keeps_every_month_s_figures()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var row = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);
        var before = await FiguresAsync(app, "2026-09", "2026-10", "2026-11");

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Dining, moveAllocations = true }));

        Assert.Equal(h.Dining, await CategoryOfAsync(app, row));
        Assert.Equal((22_000, 13_000), (await AllocatedAsync(app, 202610, h.Groceries), await AllocatedAsync(app, 202610, h.Dining)));
        Assert.Equal(before, await FiguresAsync(app, "2026-09", "2026-10", "2026-11"));
    }

    [Fact]
    public async Task Without_moveAllocations_a_category_change_leaves_the_allocations_as_they_were()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var row = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Dining }));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Groceries, moveAllocations = false }));

        Assert.Equal((30_000, 5_000), (await AllocatedAsync(app, 202610, h.Groceries), await AllocatedAsync(app, 202610, h.Dining)));
    }

    [Fact]
    public async Task The_preview_names_each_past_month_s_moves_and_saves_nothing()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var row = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);
        var steps = await app.StepCountAsync();
        var state = await app.StateAsync();

        var preview = await app.Api.Ok(app.Api.Post($"/api/transactions/{row}/allocation-moves", new { categoryId = h.Dining }));

        var month = Assert.Single(preview.GetProperty("months").EnumerateArray());
        Assert.Equal("2026-10", month.Str("month"));
        Assert.Equal([("Groceries", -8_000L), ("Dining out", 8_000L)],
            month.GetProperty("changes").EnumerateArray().Select(c => (c.Str("name")!, c.Cents("changeCents"))).OrderBy(c => c.Item2));
        Assert.Equal(steps, await app.StepCountAsync());
        Assert.Equal(state, await app.StateAsync());
    }

    [Fact]
    public async Task A_row_in_this_month_has_no_moves_and_Yes_moves_nothing()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var row = await Spend(app, h.Cash, "2026-11-05", 8_000, h.Groceries);

        var preview = await app.Api.Ok(app.Api.Post($"/api/transactions/{row}/allocation-moves", new { categoryId = h.Dining }));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Dining, moveAllocations = true }));

        Assert.Empty(preview.GetProperty("months").EnumerateArray());
        Assert.Equal((0, 0), (await AllocatedAsync(app, 202611, h.Groceries), await AllocatedAsync(app, 202611, h.Dining)));
    }

    [Fact]
    public async Task A_past_row_split_across_categories_moves_each_line_s_part()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var row = await Spend(app, h.Cash, "2026-10-15", 10_000, h.Groceries);
        var before = await FiguresAsync(app, "2026-10", "2026-11");

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new
        {
            categoryId = (Guid?)null,
            splits = new object[] { new { categoryId = h.Groceries, amountCents = -6_000 }, new { categoryId = h.Dining, amountCents = -4_000 } },
            moveAllocations = true,
        }));

        Assert.Equal((26_000, 9_000), (await AllocatedAsync(app, 202610, h.Groceries), await AllocatedAsync(app, 202610, h.Dining)));
        Assert.Equal(before, await FiguresAsync(app, "2026-10", "2026-11"));
    }

    [Fact]
    public async Task A_past_row_made_income_gives_the_old_category_s_allocation_back_to_Unallocated()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var row = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);
        var before = await FiguresAsync(app, "2026-10", "2026-11");

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { isIncome = true, categoryId = (Guid?)null, moveAllocations = true }));

        Assert.Equal(22_000, await AllocatedAsync(app, 202610, h.Groceries));
        Assert.Equal(before, await FiguresAsync(app, "2026-10", "2026-11"));
    }

    [Fact]
    public async Task A_change_that_also_moves_the_amount_moves_no_allocation()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var row = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Dining, amountCents = -9_000, moveAllocations = true }));

        Assert.Equal((30_000, 5_000), (await AllocatedAsync(app, 202610, h.Groceries), await AllocatedAsync(app, 202610, h.Dining)));
    }

    [Fact]
    public async Task A_reconciled_past_row_takes_the_change_and_its_allocations_and_stays_reconciled()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var row = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Transaction>().SingleAsync(t => t.Id == row)).State = TransactionState.Reconciled;
            await db.SaveChangesAsync();
        });

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Dining, moveAllocations = true }));

        Assert.Equal(TransactionState.Reconciled, (await app.RowAsync(row))!.State);
        Assert.Equal((22_000, 13_000), (await AllocatedAsync(app, 202610, h.Groceries), await AllocatedAsync(app, 202610, h.Dining)));
    }

    [Fact]
    public async Task A_hidden_target_takes_the_move_because_its_Available_does_not_change()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var row = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);
        await app.Api.Ok(app.Api.Post("/api/budget/2026-11/hide", new { categoryId = h.Dining }));
        var before = await FiguresAsync(app, "2026-10", "2026-11");

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Dining, moveAllocations = true }));

        Assert.Equal(13_000, await AllocatedAsync(app, 202610, h.Dining));
        Assert.Equal(before, await FiguresAsync(app, "2026-10", "2026-11"));
    }

    // A refused month's words: the preview's (question) form offers No; the answer after a Yes says the allocations stay put.
    private const string BeyondWords = "October 2026's allocations can't be moved. This would take an allocation beyond the largest amount the app can hold. Choose No to change only the category.";
    private const string BeyondAnswerWords = "October 2026's allocations can't be moved. This would take an allocation beyond the largest amount the app can hold. They stay where they are.";

    [Fact]
    public async Task A_month_whose_move_would_go_beyond_the_largest_amount_is_left_out_and_Yes_still_changes_the_category()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var row = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);
        await Put(app, "2026-10", h.Dining, BudgetService.MaxMoveCents);

        // The preview does not refuse the category change: it lists October as left out, in words that say why.
        var preview = await app.Api.Ok(app.Api.Post($"/api/transactions/{row}/allocation-moves", new { categoryId = h.Dining }));
        Assert.Empty(preview.GetProperty("months").EnumerateArray());
        var left = Assert.Single(preview.GetProperty("leftOut").EnumerateArray());
        Assert.Equal(("2026-10", BeyondWords), (left.Str("month"), left.Str("words")));

        // Nothing refuses for a left-out month: Yes changes the category, moves nothing, and its answer says October was left out.
        var answer = await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Dining, moveAllocations = true }));
        Assert.Equal(h.Dining, await CategoryOfAsync(app, row));
        Assert.Equal((30_000L, BudgetService.MaxMoveCents), (await AllocatedAsync(app, 202610, h.Groceries), await AllocatedAsync(app, 202610, h.Dining)));
        var moves = answer.GetProperty("allocationMoves");
        Assert.Empty(moves.GetProperty("months").EnumerateArray());
        Assert.Equal([("2026-10", BeyondAnswerWords)], moves.GetProperty("leftOut").EnumerateArray().Select(l => (l.Str("month"), l.Str("words"))));
    }

    [Fact]
    public async Task With_one_month_refused_Yes_moves_the_other_month_alone_and_keeps_its_figures_as_if_its_row_had_not_changed()
    {
        // September's row moves; October's would take Dining beyond the largest amount, so it is left out. Preview and write share
        // that, so Yes moves September and refuses nothing. September's move is proven on its own: the figures equal those of a
        // budget where only October's row changed category (nothing moved) and September's row stayed as it was.
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var september = await Spend(app, h.Cash, "2026-09-15", 4_000, h.Groceries);
        var october = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);
        await Put(app, "2026-10", h.Dining, BudgetService.MaxMoveCents);
        var body = new { ids = new[] { september, october }, action = "setCategory", categoryId = h.Dining };

        var preview = await app.Api.Ok(app.Api.Post("/api/transactions/bulk/allocation-moves", body));
        Assert.Equal(["2026-09"], preview.GetProperty("months").EnumerateArray().Select(m => m.Str("month")));
        Assert.Equal([("2026-10", BeyondWords)], preview.GetProperty("leftOut").EnumerateArray().Select(l => (l.Str("month"), l.Str("words"))));

        var result = await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { body.ids, body.action, body.categoryId, moveAllocations = true }));
        var moves = result.GetProperty("allocationMoves");
        Assert.Equal(["2026-09"], moves.GetProperty("months").EnumerateArray().Select(m => m.Str("month")));
        Assert.Equal([("2026-10", BeyondAnswerWords)], moves.GetProperty("leftOut").EnumerateArray().Select(l => (l.Str("month"), l.Str("words"))));
        Assert.Equal((6_000L, 4_000L), (await AllocatedAsync(app, 202609, h.Groceries), await AllocatedAsync(app, 202609, h.Dining)));
        Assert.Equal((30_000L, BudgetService.MaxMoveCents), (await AllocatedAsync(app, 202610, h.Groceries), await AllocatedAsync(app, 202610, h.Dining)));

        using var reference = new UndoApp();
        var r = await HouseholdAsync(reference);
        await Spend(reference, r.Cash, "2026-09-15", 4_000, r.Groceries);
        await Spend(reference, r.Cash, "2026-10-15", 8_000, r.Dining);
        await Put(reference, "2026-10", r.Dining, BudgetService.MaxMoveCents);
        Assert.Equal(await FiguresAsync(reference, "2026-09", "2026-10", "2026-11"), await FiguresAsync(app, "2026-09", "2026-10", "2026-11"));
    }

    [Fact]
    public async Task Card_spending_moved_out_of_a_category_it_left_overspent_moves_nothing_for_that_month_and_says_so()
    {
        // October: Groceries holds nothing and the card's 80.00 overspends it (debt, not cash overspending). Moving the allocation
        // with it would send 80.00 more to the card's payment category and lower November's Unallocated, so October stays as it is.
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        await Put(app, "2026-09", h.Groceries, 0);
        await Put(app, "2026-10", h.Groceries, 0);
        var card = await app.Api.CreateAccount("Visa", group: "credit", openingCents: 0, asAt: "2026-09-01");
        var row = (await app.Api.CreateTransaction(new { accountId = card, date = "2026-10-15", amountCents = -8_000, categoryId = h.Groceries, cleared = true })).Id();
        var before = await FiguresAsync(app, "2026-09", "2026-10", "2026-11");

        var preview = await app.Api.Ok(app.Api.Post($"/api/transactions/{row}/allocation-moves", new { categoryId = h.Dining }));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Dining, moveAllocations = true }));

        Assert.Empty(preview.GetProperty("months").EnumerateArray());
        var left = Assert.Single(preview.GetProperty("leftOut").EnumerateArray());
        Assert.Equal(("2026-10", "October 2026's allocations were left where they were: moving them would change other figures there, such as what a card payment holds."),
            (left.Str("month"), left.Str("words")));
        Assert.Equal((0, 5_000), (await AllocatedAsync(app, 202610, h.Groceries), await AllocatedAsync(app, 202610, h.Dining)));
        Assert.NotEqual(before, await FiguresAsync(app, "2026-09", "2026-10", "2026-11"));
    }

    [Fact]
    public async Task A_moved_allocation_that_is_kept_leaves_every_month_and_every_category_payment_ones_included_as_it_was()
    {
        // Card spending in a category that holds enough: the move is proven neutral and kept; the card's payment category, and every
        // other figure in every month, is unchanged.
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        await Put(app, "2026-10", h.Dining, 10_000);
        var card = await app.Api.CreateAccount("Visa", group: "credit", openingCents: 0, asAt: "2026-09-01");
        var row = (await app.Api.CreateTransaction(new { accountId = card, date = "2026-10-15", amountCents = -8_000, categoryId = h.Groceries, cleared = true })).Id();
        var before = await FiguresAsync(app, "2026-09", "2026-10", "2026-11", "2026-12");

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Dining, moveAllocations = true }));

        Assert.Equal((22_000, 18_000), (await AllocatedAsync(app, 202610, h.Groceries), await AllocatedAsync(app, 202610, h.Dining)));
        Assert.Equal(before, await FiguresAsync(app, "2026-09", "2026-10", "2026-11", "2026-12"));
    }

    // ---- What the write applied ----

    [Fact]
    public async Task The_answer_says_what_the_write_moved_not_what_the_preview_offered()
    {
        // October: Groceries holds 300.00 and the card's 80.00 is in it, so the preview offers to move it. Before Yes, another tab
        // empties Groceries for September and October: the card spending now overspends it, the write's own plan leaves October
        // out, and its answer says so and moves nothing.
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var card = await app.Api.CreateAccount("Visa", group: "credit", openingCents: 0, asAt: "2026-09-01");
        var row = (await app.Api.CreateTransaction(new { accountId = card, date = "2026-10-15", amountCents = -8_000, categoryId = h.Groceries, cleared = true })).Id();
        var preview = await app.Api.Ok(app.Api.Post($"/api/transactions/{row}/allocation-moves", new { categoryId = h.Dining }));
        Assert.Equal("2026-10", Assert.Single(preview.GetProperty("months").EnumerateArray()).Str("month"));
        await Put(app, "2026-09", h.Groceries, 0);
        await Put(app, "2026-10", h.Groceries, 0);

        var answer = await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Dining, moveAllocations = true }));

        var moves = answer.GetProperty("allocationMoves");
        Assert.Empty(moves.GetProperty("months").EnumerateArray());
        Assert.Equal("2026-10", Assert.Single(moves.GetProperty("leftOut").EnumerateArray()).Str("month"));
        Assert.Equal((0, 5_000), (await AllocatedAsync(app, 202610, h.Groceries), await AllocatedAsync(app, 202610, h.Dining)));
    }

    [Fact]
    public async Task The_answer_lists_the_moves_made_and_says_nothing_when_no_choice_was_sent()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var september = await Spend(app, h.Cash, "2026-09-20", 2_000, h.Groceries);
        var october = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);

        var moved = await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids = new[] { september, october }, action = "setCategory", categoryId = h.Dining, moveAllocations = true }));
        var declined = await app.Api.Ok(app.Api.Patch($"/api/transactions/{september}", new { categoryId = h.Groceries, moveAllocations = false }));
        var plain = await app.Api.Ok(app.Api.Patch($"/api/transactions/{october}", new { memo = "no choice sent" }));

        Assert.Equal(["2026-09", "2026-10"], moved.GetProperty("allocationMoves").GetProperty("months").EnumerateArray().Select(m => m.Str("month")));
        // No: nothing applied, so no months, whatever the plan would have moved.
        Assert.Empty(declined.GetProperty("allocationMoves").GetProperty("months").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, plain.GetProperty("allocationMoves").ValueKind);
    }

    [Fact]
    public async Task A_stored_row_the_engine_refuses_proposes_nothing_the_write_is_saved_and_a_warning_names_only_counts_and_the_type()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var card = await app.Api.CreateAccount("Visa", group: "credit", openingCents: 0, asAt: "2026-09-01");
        var payment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        // Card spending on a payment category, which no write path accepts: stored directly, as old data might be.
        var broken = Guid.NewGuid();
        await app.WithDbAsync(async db =>
        {
            db.Add(new Transaction { Id = broken, AccountId = card, Date = new DateOnly(2026, 10, 6), AmountCents = -200, CategoryId = payment, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });

        var answer = await app.Api.Ok(app.Api.Patch($"/api/transactions/{broken}", new { categoryId = h.Dining, moveAllocations = true }));

        Assert.Equal(h.Dining, await CategoryOfAsync(app, broken));
        Assert.Empty(answer.GetProperty("allocationMoves").GetProperty("months").EnumerateArray());

        // The same change, judged in a scope of its own with a captured log: nothing proposed, one warning of counts and a type name.
        var logs = new Budgeting.Api.Tests.Auth.LogCapture();
        using var factory = Microsoft.Extensions.Logging.LoggerFactory.Create(b => b.AddProvider(logs));
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(TestHost.DefaultBudgetId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var follow = new CategoryChangeAllocations(db, scope.ServiceProvider.GetRequiredService<BudgetSnapshotLoader>(), app.Clock, factory, scope.ServiceProvider.GetRequiredService<BudgetService>());
        var stored = await db.Set<Transaction>().SingleAsync(t => t.Id == broken);
        // As the row stood before the write (on the payment category), and as the write would leave it.
        db.Entry(stored).Property(t => t.CategoryId).OriginalValue = payment;
        stored.CategoryId = h.Groceries;

        Assert.Empty((await follow.PendingAsync()).Plan.Shifts);
        var line = Assert.Single(logs.Lines, l => l.StartsWith("Warning ", StringComparison.Ordinal));
        Assert.Contains(nameof(ArgumentException), line, StringComparison.Ordinal);
        Assert.DoesNotContain(broken.ToString(), line, StringComparison.Ordinal);
    }

    // ---- Cost ----

    /// <summary>Counts commands carrying a tag while armed.</summary>
    private sealed class TagCounter : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _counts = new();
        public bool Armed { get; set; }
        public int Of(string tag) => _counts.GetValueOrDefault(tag);

        private void Count(System.Data.Common.DbCommand command)
        {
            if (!Armed) return;
            foreach (var tag in new[] { CategoryChangeAllocations.ProposalTag, BudgetSnapshotLoader.LoadTag })
                if (command.CommandText.Contains(tag, StringComparison.Ordinal)) _counts.AddOrUpdate(tag, 1, (_, n) => n + 1);
        }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task A_change_reads_nothing_more_for_this_month_s_row_accounts_and_categories_for_a_past_one_and_the_budget_only_when_something_moves()
    {
        var counter = new TagCounter();
        using var app = new UndoApp(counter);
        var h = await HouseholdAsync(app);
        var current = await Spend(app, h.Cash, "2026-11-05", 1_000, h.Groceries);
        var past = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);

        async Task<(int Proposal, int Budget)> Reads(Func<Task> work)
        {
            var (p0, b0) = (counter.Of(CategoryChangeAllocations.ProposalTag), counter.Of(BudgetSnapshotLoader.LoadTag));
            counter.Armed = true;
            await work();
            counter.Armed = false;
            return (counter.Of(CategoryChangeAllocations.ProposalTag) - p0, counter.Of(BudgetSnapshotLoader.LoadTag) - b0);
        }

        Assert.Equal((0, 0), await Reads(() => app.Api.Ok(app.Api.Post($"/api/transactions/{current}/allocation-moves", new { memo = "this month" }))));
        Assert.Equal((0, 0), await Reads(() => app.Api.Ok(app.Api.Patch($"/api/transactions/{current}", new { categoryId = h.Dining, moveAllocations = true }))));
        var memo = await Reads(() => app.Api.Ok(app.Api.Post($"/api/transactions/{past}/allocation-moves", new { memo = "a past note" })));
        Assert.True(memo.Proposal > 0);
        Assert.Equal(0, memo.Budget);
        Assert.Equal(1, (await Reads(() => app.Api.Ok(app.Api.Post($"/api/transactions/{past}/allocation-moves", new { categoryId = h.Dining })))).Budget);
    }

    // ---- Ticks and bulk clear (owner to confirm) ----

    [Fact]
    public async Task A_tick_that_gives_a_past_loan_payment_its_payment_category_moves_nothing_and_says_the_allocations_stayed()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var loan = await app.Api.CreateAccount("Home loan", group: "loan", openingCents: -1_000_000, asAt: "2026-09-01",
            loan: new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" });
        // Stored from before 4 December 2026: a loan payment in October filed under Groceries, not yet cleared.
        var one = (await Budgeting.Api.Tests.Ingest.ImportKit.AddAsync(app.Services, Budgeting.Api.Tests.Ingest.ImportKit.Transfer(h.Cash, "kp:1", loan, "kp:2",
            amountCents: -5_000, categoryId: h.Groceries, state: TransactionState.Uncleared, date: "2026-10-12"))).TransactionId!.Value;
        var two = (await Budgeting.Api.Tests.Ingest.ImportKit.AddAsync(app.Services, Budgeting.Api.Tests.Ingest.ImportKit.Transfer(h.Cash, "kp:3", loan, "kp:4",
            amountCents: -6_000, categoryId: h.Groceries, state: TransactionState.Uncleared, date: "2026-10-13"))).TransactionId!.Value;
        var plain = await Spend(app, h.Cash, "2026-10-20", 1_000, h.Groceries);
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Transaction>().SingleAsync(t => t.Id == plain)).State = TransactionState.Uncleared;
            await db.SaveChangesAsync();
        });

        var ticked = await app.Api.Ok(app.Api.Patch($"/api/transactions/{one}", new { state = "cleared" }));
        var bulk = await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids = new[] { two }, action = "clear" }));
        var plainTick = await app.Api.Ok(app.Api.Patch($"/api/transactions/{plain}", new { state = "cleared" }));

        Assert.True(ticked.GetProperty("allocationsStayed").GetBoolean());
        Assert.True(bulk.GetProperty("allocationsStayed").GetBoolean());
        Assert.False(plainTick.GetProperty("allocationsStayed").GetBoolean());
        Assert.NotEqual(h.Groceries, await CategoryOfAsync(app, one));
        Assert.Equal(30_000, await AllocatedAsync(app, 202610, h.Groceries));
    }

    // ---- Ticked rows and everything matching ----

    [Fact]
    public async Task Yes_on_ticked_rows_moves_each_past_month_s_spending_and_lists_the_moves()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var september = await Spend(app, h.Cash, "2026-09-20", 2_000, h.Groceries);
        var october = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);
        var november = await Spend(app, h.Cash, "2026-11-05", 1_000, h.Groceries);
        // November is this month: its row changes category as any does, and moves nothing.
        var before = await FiguresAsync(app, "2026-09", "2026-10");
        var body = new { ids = new[] { september, october, november }, action = "setCategory", categoryId = h.Dining };

        var preview = await app.Api.Ok(app.Api.Post("/api/transactions/bulk/allocation-moves", body));
        await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { body.ids, body.action, body.categoryId, moveAllocations = true }));

        Assert.Equal(["2026-09", "2026-10"], preview.GetProperty("months").EnumerateArray().Select(m => m.Str("month")));
        Assert.Equal((8_000, 2_000), (await AllocatedAsync(app, 202609, h.Groceries), await AllocatedAsync(app, 202609, h.Dining)));
        Assert.Equal((22_000, 13_000), (await AllocatedAsync(app, 202610, h.Groceries), await AllocatedAsync(app, 202610, h.Dining)));
        Assert.Equal(before, await FiguresAsync(app, "2026-09", "2026-10"));

        var moves = await app.Api.Get($"/api/budget/2026-10/categories/{h.Groceries}/moves");
        var line = moves.GetProperty("lines")[0];
        Assert.Equal(("movedWithSpending", h.Dining, -8_000L), (line.Str("kind"), line.GetProperty("otherCategoryId").GetGuid(), line.Cents("deltaCents")));
    }

    [Fact]
    public async Task The_whole_change_is_one_undo_step_that_restores_rows_and_allocations_together()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var september = await Spend(app, h.Cash, "2026-09-20", 2_000, h.Groceries);
        var october = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);
        var steps = await app.StepCountAsync();

        var step = await app.RoundTripAsync(() => app.Api.Ok(app.Api.Post("/api/transactions/bulk",
            new { ids = new[] { september, october }, action = "setCategory", categoryId = h.Dining, moveAllocations = true })));

        Assert.Equal(steps + 1, await app.StepCountAsync());
        var redone = await app.Redo(step);
        Assert.Equal(["2026-09", "2026-10"], redone.GetProperty("months").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(2, redone.GetProperty("transactionIds").GetArrayLength());
        Assert.Equal(22_000, await AllocatedAsync(app, 202610, h.Groceries));
    }

    [Fact]
    public async Task Undo_of_the_change_is_stale_once_an_allocation_it_moved_has_changed_and_changes_nothing()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var row = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Dining, moveAllocations = true })));
        await Put(app, "2026-10", h.Dining, 14_000);
        var state = await app.StateAsync();

        await UndoApp.Refused(await app.UndoResponse(step), HttpStatusCode.Conflict, "undo_stale");

        Assert.Equal(state, await app.StateAsync());
    }

    [Fact]
    public async Task Everything_matching_takes_Yes_and_its_preview_leaves_the_count_and_fingerprint_as_shown()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);
        await Spend(app, h.Cash, "2026-10-16", 1_000, h.Groceries);
        var filter = new { category = h.Groceries.ToString() };
        var read = await app.Api.Get($"/api/transactions?category={h.Groceries}");
        var (count, fingerprint) = (read.GetProperty("totalCount").GetInt32(), read.GetProperty("fingerprint").GetString());
        var body = new { action = "setCategory", categoryId = h.Dining, filter, expectedCount = count, fingerprint };

        var preview = await app.Api.Ok(app.Api.Post("/api/transactions/bulk/allocation-moves", body));
        var again = await app.Api.Get($"/api/transactions?category={h.Groceries}");
        var result = await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { body.action, body.categoryId, filter, expectedCount = count, fingerprint, moveAllocations = true }));

        Assert.Equal(9_000, Assert.Single(preview.GetProperty("months").EnumerateArray()).GetProperty("changes").EnumerateArray().Max(c => c.Cents("changeCents")));
        Assert.Equal((count, fingerprint), (again.GetProperty("totalCount").GetInt32(), again.GetProperty("fingerprint").GetString()));
        Assert.Equal(2, result.GetProperty("changed").GetInt32());
        Assert.Equal((21_000, 14_000), (await AllocatedAsync(app, 202610, h.Groceries), await AllocatedAsync(app, 202610, h.Dining)));
    }

    [Fact]
    public async Task The_preview_of_everything_matching_refuses_a_list_that_changed_as_the_write_does()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);
        var read = await app.Api.Get($"/api/transactions?category={h.Groceries}");
        await Spend(app, h.Cash, "2026-10-16", 1_000, h.Groceries);

        await UndoApp.Refused(await app.Api.Post("/api/transactions/bulk/allocation-moves", new
        {
            action = "setCategory", categoryId = h.Dining, filter = new { category = h.Groceries.ToString() },
            expectedCount = read.GetProperty("totalCount").GetInt32(), fingerprint = read.GetProperty("fingerprint").GetString(),
        }), HttpStatusCode.Conflict, TransactionWriter.BulkCountChangedCode);
    }

    // ---- The one write ----

    /// <summary>
    /// A Yes and a typed allocation to the same month and category at once (the typed one interleaved by hand inside the Yes,
    /// after it has read and before it saves): the serialisable transaction lets one land and answers the other 409, nothing of
    /// it saved. The race needs Postgres (the sqlite test host shares one connection), so it runs in CI only; what it rests on,
    /// that the write asks for a serialisable transaction, is shown on any database above.
    /// </summary>
    [Budgeting.Api.Tests.Budgets.PostgresFact]
    public async Task A_Yes_racing_a_typed_allocation_to_the_same_month_lets_one_land_and_the_other_answers_409_with_nothing_saved()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var row = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);
        HttpStatusCode? raced = null;
        app.Race.When = db => db.ChangeTracker.Entries<AllocationChange>().Any(e => e.State == EntityState.Added && e.Entity.Kind == AllocationChangeKind.MovedWithSpending);
        app.Race.Race = async () => raced = (await app.Api.Put($"/api/budget/2026-10/categories/{h.Groceries}", new { allocatedCents = 25_000 })).StatusCode;

        var first = await app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Dining, moveAllocations = true });

        Assert.True(app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, raced);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        Assert.Equal(h.Groceries, await CategoryOfAsync(app, row));
        Assert.Equal((25_000, 5_000), (await AllocatedAsync(app, 202610, h.Groceries), await AllocatedAsync(app, 202610, h.Dining)));
    }

    [Fact]
    public async Task Allocations_never_move_with_a_category_change_outside_the_serialisable_transaction()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(TestHost.DefaultBudgetId);
        var budget = scope.ServiceProvider.GetRequiredService<BudgetService>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => budget.MoveWithCategoryChangeAsync(
            [new Budgeting.Engine.BudgetMaths.AllocationShift(new Budgeting.Engine.YearMonth(2026, 10), h.Dining, Budgeting.Engine.Money.FromCents(100))]));
    }

    [Fact]
    public async Task Yes_runs_in_the_serialisable_transaction_that_every_allocation_write_runs_in_and_a_plain_change_does_not()
    {
        using var app = new UndoApp();
        var h = await HouseholdAsync(app);
        var row = await Spend(app, h.Cash, "2026-10-15", 8_000, h.Groceries);

        app.Levels.Clear();
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Dining }));
        Assert.DoesNotContain(IsolationLevel.Serializable, app.Levels.Seen);

        app.Levels.Clear();
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = h.Groceries, moveAllocations = true }));
        Assert.Contains(IsolationLevel.Serializable, app.Levels.Seen);

        app.Levels.Clear();
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids = new[] { row }, action = "setCategory", categoryId = h.Dining, moveAllocations = true })));
        Assert.Contains(IsolationLevel.Serializable, app.Levels.Seen);

        // Its undo, holding allocations, runs there too; a register step holding none does not.
        app.Levels.Clear();
        await app.Undo(step);
        Assert.Contains(IsolationLevel.Serializable, app.Levels.Seen);
        var plain = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "plain" })));
        app.Levels.Clear();
        await app.Undo(plain);
        Assert.DoesNotContain(IsolationLevel.Serializable, app.Levels.Seen);
    }
}
