using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// The one-off start-up step that marks as <c>IsBalancing</c> the balancing rows a reconcile added on a card or loan before
/// the flag existed (<see cref="BalancingBackfill"/>), found as narrowly as the reconcile's own shape allows. Rows are stored
/// straight into the database, as the old reconcile left them. All names and figures are invented.
/// </summary>
public class BalancingBackfillTests
{
    private static readonly object Loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };
    private static readonly DateTimeOffset Made = new(2026, 11, 20, 3, 15, 0, TimeSpan.Zero);

    /// <summary>
    /// A row as the reconcile before the flag stored it: the memo, the amount, no category, payee, income or transfer, reconciled,
    /// and the reconcile's record on the account a moment later. <paramref name="change"/> makes a look-alike that differs in one way.
    /// </summary>
    private static async Task<Guid> OldBalancingRow(FixedDateApp app, Guid account, Action<Transaction>? change = null, bool withRecord = true, Guid? budgetId = null)
    {
        var row = new Transaction
        {
            AccountId = account, Date = new DateOnly(2026, 11, 20), AmountCents = -1234, Memo = Reconciler.BalancingMemo,
            State = TransactionState.Reconciled, CreatedAt = Made,
        };
        change?.Invoke(row);
        await app.WithDbAsync(async db =>
        {
            db.Add(row);
            if (withRecord) db.Add(new Reconciliation { AccountId = account, At = Made.AddMilliseconds(3), BalanceCents = -1234 });
            await db.SaveChangesAsync();
        }, budgetId);
        return row.Id;
    }

    private static async Task<bool> Marked(FixedDateApp app, Guid id, Guid? budgetId = null)
    {
        var marked = false;
        await app.WithDbAsync(async db => marked = (await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id)).IsBalancing, budgetId);
        return marked;
    }

    [Fact]
    public async Task An_old_balancing_row_on_a_card_or_loan_is_marked_and_stops_asking_for_a_category()
    {
        using var app = new FixedDateApp("2026-11-30");
        var card = await app.Api.CreateAccount("Bb Card", group: "credit");
        var loan = await app.Api.CreateAccount("Bb Loan", group: "loan", openingCents: -500000, loan: Loan);
        var onCard = await OldBalancingRow(app, card);
        var onLoan = await OldBalancingRow(app, loan);
        Assert.Equal(1, (await app.Api.Account(card)).GetProperty("attentionCount").GetInt32());

        var marked = await BalancingBackfill.RunAsync(app.Services, NullLogger.Instance);

        Assert.Equal(2, marked);
        Assert.True(await Marked(app, onCard));
        Assert.True(await Marked(app, onLoan));
        Assert.Equal(0, (await app.Api.Account(card)).GetProperty("attentionCount").GetInt32());
    }

    [Fact]
    public async Task An_old_balancing_row_unlocked_since_and_never_edited_is_marked_and_no_longer_blocks_a_reconcile()
    {
        using var app = new FixedDateApp("2026-11-30");
        var card = await app.Api.CreateAccount("Bb Unlocked Card", group: "credit");
        var row = await OldBalancingRow(app, card, t => t.State = TransactionState.Cleared);
        var cleared = (await app.Api.Account(card)).Cents("clearedBalanceCents");
        await TestApi.Problem(await app.Api.Post($"/api/accounts/{card}/reconcile", new { bankBalanceCents = cleared, addBalancingTransaction = false }),
            System.Net.HttpStatusCode.Conflict);

        Assert.Equal(1, await BalancingBackfill.RunAsync(app.Services, NullLogger.Instance));

        Assert.True(await Marked(app, row));
        await app.Api.Ok(app.Api.Post($"/api/accounts/{card}/reconcile", new { bankBalanceCents = cleared, addBalancingTransaction = false }));
    }

    [Fact]
    public async Task Rows_that_differ_from_the_reconciles_shape_in_any_way_are_left_alone()
    {
        using var app = new FixedDateApp("2026-11-30");
        var card = await app.Api.CreateAccount("Bb Look Card", group: "credit");
        var cash = await app.Api.CreateAccount("Bb Look Cash");
        // An account of its own: a reconcile record on the shared card would match it.
        var unrecorded = await app.Api.CreateAccount("Bb Look Unrecorded", group: "credit");
        var food = await app.Api.NewCategory("Bb Look Food");
        var payee = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-02", amountCents = -100, categoryId = food, payeeName = "Bb Shop" }))
            .GetProperty("payeeId").GetGuid();

        var lookAlikes = new Dictionary<string, Guid>
        {
            ["another memo"] = await OldBalancingRow(app, card, t => t.Memo = "Balancing transaction for November"),
            ["on cash"] = await OldBalancingRow(app, cash),
            ["a category"] = await OldBalancingRow(app, card, t => t.CategoryId = food),
            ["income"] = await OldBalancingRow(app, card, t => t.IsIncome = true),
            ["a payee"] = await OldBalancingRow(app, card, t => t.PayeeId = payee),
            ["uncleared"] = await OldBalancingRow(app, card, t => t.State = TransactionState.Uncleared),
            ["an import id"] = await OldBalancingRow(app, card, t => t.ImportId = "bb-import-1"),
            ["a starting balance"] = await OldBalancingRow(app, card, t => t.IsStartingBalance = true),
            ["waiting for approval"] = await OldBalancingRow(app, card, t => t.NeedsApproval = true),
            ["no reconcile record"] = await OldBalancingRow(app, unrecorded, withRecord: false),
            ["a record from another time"] = await OldBalancingRow(app, card, t => t.CreatedAt = Made.AddHours(-2)),
        };
        // A split with the memo: lines carry the categories, so it is no balancing row.
        var split = await OldBalancingRow(app, card);
        await app.WithDbAsync(async db =>
        {
            db.Add(new Transaction { AccountId = card, Date = new DateOnly(2026, 11, 20), AmountCents = -1234, CategoryId = food, SplitParentId = split,
                State = TransactionState.Reconciled, CreatedAt = Made });
            await db.SaveChangesAsync();
        });
        lookAlikes["a split"] = split;

        var marked = await BalancingBackfill.RunAsync(app.Services, NullLogger.Instance);

        foreach (var (name, id) in lookAlikes) Assert.False(await Marked(app, id), name);
        Assert.Equal(0, marked);
    }

    [Fact]
    public async Task A_transfer_leg_with_the_memo_is_left_alone()
    {
        using var app = new FixedDateApp("2026-11-30");
        var card = await app.Api.CreateAccount("Bb Leg Card", group: "credit");
        var other = await app.Api.CreateAccount("Bb Leg Other", group: "credit");
        var leg = await OldBalancingRow(app, card, t => { t.TransferAccountId = other; t.TransferPairId = Guid.NewGuid(); });

        Assert.Equal(0, await BalancingBackfill.RunAsync(app.Services, NullLogger.Instance));
        Assert.False(await Marked(app, leg));
    }

    [Fact]
    public async Task Running_it_again_marks_nothing_more()
    {
        using var app = new FixedDateApp("2026-11-30");
        var card = await app.Api.CreateAccount("Bb Again Card", group: "credit");
        await OldBalancingRow(app, card);

        Assert.Equal(1, await BalancingBackfill.RunAsync(app.Services, NullLogger.Instance));
        Assert.Equal(0, await BalancingBackfill.RunAsync(app.Services, NullLogger.Instance));
    }

    [Fact]
    public async Task A_budget_that_fails_is_logged_by_id_and_type_and_the_others_are_still_marked()
    {
        var race = new Budgeting.Api.Tests.Ingest.RaceBeforeSave();
        using var app = new FixedDateApp("2026-11-30", race);
        var other = await BudgetKit.CreateBudgetAsync(app.Api.Client, "Balancing fails");
        var failingCard = await app.Api.ForBudget(other).CreateAccount("Bb Failing Card", group: "credit");
        var failing = await OldBalancingRow(app, failingCard, budgetId: other);
        var card = await app.Api.CreateAccount("Bb Working Card", group: "credit");
        var working = await OldBalancingRow(app, card);
        race.When = db => db.ChangeTracker.Entries<Transaction>().Any(e => e.State == EntityState.Modified && e.Entity.Id == failing);
        // The save reaches the database and fails there: the row it marks is gone by then.
        race.Race = () => app.WithDbAsync(async db =>
        {
            db.Remove(await db.Set<Transaction>().SingleAsync(t => t.Id == failing));
            await db.SaveChangesAsync();
        }, other);
        var logs = new Budgeting.Api.Tests.Auth.LogCapture();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));

        var marked = await BalancingBackfill.RunAsync(app.Services, factory.CreateLogger("test"));

        Assert.True(race.Ran);
        Assert.Equal(1, marked);
        Assert.True(await Marked(app, working));
        var line = Assert.Single(logs.Lines, l => l.StartsWith("Error ", StringComparison.Ordinal));
        Assert.Contains(other.ToString(), line, StringComparison.Ordinal);
        Assert.Contains(nameof(DbUpdateConcurrencyException), line, StringComparison.Ordinal);
    }

    [Fact]
    public void It_runs_at_start_up()
    {
        using var app = new FixedDateApp("2026-11-30");
        Assert.Contains(app.Services.GetServices<IHostedService>(), s => s.GetType().Name == "BalancingStartup");
    }
}
