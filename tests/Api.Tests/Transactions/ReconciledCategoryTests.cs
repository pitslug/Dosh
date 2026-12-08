using System.Net;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Import;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// A reconciled transaction's category may change without an unlock (owner, 2 December 2026): the lock protects the bank
/// balance, and a category moves budget figures only. Everything that affects a balance or the statement stays locked.
/// All names and figures are invented.
/// </summary>
public class ReconciledCategoryTests(TestHost host) : IClassFixture<TestHost>
{
    private const string Locked = "This transaction is reconciled. Unlock it before changing it.";
    private static readonly object Loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };

    private readonly TestApi _api = new(host.CreateClient());

    private static async Task Reconcile(TestApi api, Guid account)
    {
        var cleared = (await api.Account(account)).Cents("clearedBalanceCents");
        var result = await api.Ok(api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = cleared, addBalancingTransaction = false }));
        Assert.True(result.GetProperty("reconciled").GetBoolean());
    }

    /// <summary>A cash account holding one reconciled purchase of -40.00 in <paramref name="category"/>.</summary>
    private async Task<(Guid Account, Guid Row)> ReconciledPurchase(string name, Guid category, string payee = "Rc Corner Shop")
    {
        var account = await _api.CreateAccount(name, openingCents: 100000);
        var row = (await _api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-05", amountCents = -4000, payeeName = payee, memo = "weekly", categoryId = category, cleared = true,
        })).Id();
        await Reconcile(_api, account);
        return (account, row);
    }

    private Task<HttpResponseMessage> Patch(Guid row, object body) => _api.Patch($"/api/transactions/{row}", body);

    /// <summary>
    /// A hand edit the reconcile's lock refuses (docs/SPEC.md 4.4): 409 with code <c>reconciled_locked</c> and the question's words,
    /// which name the payee and the locked fields the edit changes (<c>ReconciledSaveTests</c> checks the words themselves).
    /// </summary>
    private static async Task AssertLockedAsync(Task<HttpResponseMessage> request)
    {
        var response = await request;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"Expected 409, got {(int)response.StatusCode}: {text}");
        var root = System.Text.Json.JsonDocument.Parse(text).RootElement;
        Assert.Equal(ReconciledLock.Code, root.GetProperty("code").GetString());
        Assert.Contains(" is reconciled. Saving changes its ", root.GetProperty("detail").GetString());
    }

    /// <summary>Everything a reconcile protects on an account: both balances, the reconciliations and the lock's token.</summary>
    private async Task<string> Lock(Guid account)
    {
        var view = await _api.Account(account);
        var text = $"{view.Cents("balanceCents")}|{view.Cents("clearedBalanceCents")}|{view.GetProperty("lastReconciledAt").GetRawText()}";
        await host.WithDbAsync(async db =>
        {
            var row = await db.Set<Account>().AsNoTracking().SingleAsync(a => a.Id == account);
            var recs = (await db.Set<Reconciliation>().AsNoTracking().Where(r => r.AccountId == account).ToListAsync())
                .OrderBy(r => r.Id).Select(r => $"{r.Id}:{r.At.UtcTicks}:{r.BalanceCents}");
            text += $"|{row.ReconcileRevision}|{string.Join(",", recs)}";
        });
        return text;
    }

    private async Task<Transaction> Stored(Guid id)
    {
        Transaction? row = null;
        await host.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id));
        return row!;
    }

    private async Task<List<Transaction>> LinesOf(Guid parent)
    {
        List<Transaction> lines = [];
        await host.WithDbAsync(async db => lines = (await db.Set<Transaction>().AsNoTracking().Where(t => t.SplitParentId == parent).ToListAsync())
            .OrderBy(t => t.CreatedAt).ToList());
        return lines;
    }

    /// <summary>
    /// A loan payment stored with another category (as an import or a row from before 4 December 2026 has it): entered by
    /// hand, so it takes the loan's payment category, then re-pointed in the database. Returns the cash leg and the payment
    /// category.
    /// </summary>
    private async Task<(Guid CashLeg, Guid Payment)> LoanPaymentStoredIn(Guid cash, Guid loan, Guid category, bool cleared)
    {
        var cashLeg = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -5000, transferAccountId = loan, cleared })).Id();
        await StoreCategory(cashLeg, category);
        return (cashLeg, (await _api.Account(loan)).GetProperty("paymentCategoryId").GetGuid());
    }

    /// <summary>Points a stored row at a category by a direct write, as an import or older data may have it.</summary>
    private Task StoreCategory(Guid row, Guid? category) => host.WithDbAsync(async db =>
    {
        (await db.Set<Transaction>().SingleAsync(t => t.Id == row)).CategoryId = category;
        await db.SaveChangesAsync();
    });

    // ---- Allowed ----

    [Fact]
    public async Task A_reconciled_rows_category_changes_without_an_unlock_and_nothing_a_reconcile_protects_moves()
    {
        var food = await _api.NewCategory("Rc Plain Food");
        var fuel = await _api.NewCategory("Rc Plain Fuel");
        var (account, row) = await ReconciledPurchase("Rc Plain Cash", food);
        var lockBefore = await Lock(account);
        var original = await Stored(row);

        var edited = await _api.Ok(Patch(row, new { categoryId = fuel }));

        Assert.Equal(fuel, edited.GetProperty("categoryId").GetGuid());
        Assert.Equal("reconciled", edited.Str("state"));
        Assert.Equal(lockBefore, await Lock(account));
        var stored = await Stored(row);
        Assert.Equal((TransactionState.Reconciled, -4000L, "weekly"), (stored.State, stored.AmountCents, stored.Memo));
        Assert.Equal((original.Date, original.AccountId, original.PayeeId), (stored.Date, stored.AccountId, stored.PayeeId));
        Assert.NotNull(stored.PayeeId);
        Assert.True(stored.Revision > original.Revision);
    }

    [Fact]
    public async Task A_reconciled_row_switches_from_a_category_to_income_and_back()
    {
        var gifts = await _api.NewCategory("Rc Income Gifts");
        var account = await _api.CreateAccount("Rc Income Cash");
        var row = (await _api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = 2500, categoryId = gifts, cleared = true })).Id();
        await Reconcile(_api, account);
        var lockBefore = await Lock(account);

        var income = await _api.Ok(Patch(row, new { isIncome = true }));
        Assert.True(income.GetProperty("isIncome").GetBoolean());
        Assert.Equal(JsonValueKind.Null, income.GetProperty("categoryId").ValueKind);
        var back = await _api.Ok(Patch(row, new { categoryId = gifts }));
        Assert.False(back.GetProperty("isIncome").GetBoolean());
        Assert.Equal(gifts, back.GetProperty("categoryId").GetGuid());
        Assert.Equal("reconciled", back.Str("state"));
        Assert.Equal(lockBefore, await Lock(account));
    }

    [Fact]
    public async Task A_change_that_sends_locked_fields_with_the_values_they_already_have_is_a_category_change()
    {
        var food = await _api.NewCategory("Rc Same Food");
        var fuel = await _api.NewCategory("Rc Same Fuel");
        var (account, row) = await ReconciledPurchase("Rc Same Cash", food, payee: "Rc Same Shop");

        var edited = await _api.Ok(Patch(row, new
        {
            accountId = account, date = "2026-11-05", amountCents = -4000, payeeName = "rc same shop", memo = " weekly ", categoryId = fuel,
        }));

        Assert.Equal(fuel, edited.GetProperty("categoryId").GetGuid());
        Assert.Equal(("reconciled", "Rc Same Shop"), (edited.Str("state"), edited.Str("payeeName")));
    }

    [Fact]
    public async Task Save_on_a_reconciled_row_with_approveIfReady_changes_the_category_and_it_stays_reconciled()
    {
        var food = await _api.NewCategory("Rc Approve Food");
        var fuel = await _api.NewCategory("Rc Approve Fuel");
        var (_, row) = await ReconciledPurchase("Rc Approve Cash", food);

        var edited = await _api.Ok(Patch(row, new { categoryId = fuel, approveIfReady = true }));

        Assert.Equal((fuel, "reconciled", false), (edited.GetProperty("categoryId").GetGuid(), edited.Str("state"), edited.GetProperty("needsApproval").GetBoolean()));
    }

    [Fact]
    public async Task A_reconciled_splits_line_categories_change_in_place_and_its_lines_stay_reconciled()
    {
        var food = await _api.NewCategory("Rc Split Food");
        var fuel = await _api.NewCategory("Rc Split Fuel");
        var fun = await _api.NewCategory("Rc Split Fun");
        var account = await _api.CreateAccount("Rc Split Cash", openingCents: 100000);
        var row = (await _api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-05", amountCents = -9000, cleared = true,
            splits = new[] { new { categoryId = food, amountCents = -2000, memo = "snacks" }, new { categoryId = fuel, amountCents = -7000, memo = "" } },
        })).Id();
        await Reconcile(_api, account);
        var lockBefore = await Lock(account);
        var linesBefore = await LinesOf(row);
        var revisionBefore = (await Stored(row)).Revision;

        var edited = await _api.Ok(Patch(row, new
        {
            splits = new[] { new { categoryId = fun, amountCents = -2000, memo = "snacks" }, new { categoryId = fuel, amountCents = -7000, memo = "" } },
        }));

        Assert.Equal("reconciled", edited.Str("state"));
        var lines = await LinesOf(row);
        Assert.Equal(linesBefore.Select(l => l.Id), lines.Select(l => l.Id));
        Assert.Equal(new Guid?[] { fun, fuel }, lines.Select(l => l.CategoryId));
        Assert.All(lines, l => Assert.Equal(TransactionState.Reconciled, l.State));
        Assert.True((await Stored(row)).Revision > revisionBefore);
        Assert.Equal(lockBefore, await Lock(account));
    }

    [Fact]
    public async Task A_reconciled_cash_leg_of_a_tracking_transfer_changes_its_category_from_the_cash_leg()
    {
        var food = await _api.NewCategory("Rc Cash Leg Food");
        var fuel = await _api.NewCategory("Rc Cash Leg Fuel");
        var cash = await _api.CreateAccount("Rc Cash Leg Cash", openingCents: 100000);
        var loan = await _api.CreateAccount("Rc Cash Leg Super", group: "tracking", openingCents: 500000, trackingKind: "super");
        var cashLeg = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -5000, transferAccountId = loan, categoryId = food, cleared = true })).Id();
        await Reconcile(_api, cash);
        var lockBefore = await Lock(cash);

        var edited = await _api.Ok(Patch(cashLeg, new { categoryId = fuel }));

        Assert.Equal((fuel, "reconciled"), (edited.GetProperty("categoryId").GetGuid(), edited.Str("state")));
        Assert.Equal(lockBefore, await Lock(cash));
    }

    [Fact]
    public async Task A_tracking_transfers_category_on_a_reconciled_cash_leg_changes_from_the_open_tracking_leg()
    {
        var food = await _api.NewCategory("Rc Open Leg Food");
        var fuel = await _api.NewCategory("Rc Open Leg Fuel");
        var cash = await _api.CreateAccount("Rc Open Leg Cash", openingCents: 100000);
        var loan = await _api.CreateAccount("Rc Open Leg Super", group: "tracking", openingCents: 500000, trackingKind: "super");
        var cashLeg = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -5000, transferAccountId = loan, categoryId = food, cleared = true })).Id();
        var loanLeg = (await _api.Transactions(loan)).EnumerateArray().Single(t => t.Cents("amountCents") == 5000).Id();
        await Reconcile(_api, cash);
        Assert.Equal("uncleared", (await _api.Transaction(loan, loanLeg)).Str("state"));

        await _api.Ok(Patch(loanLeg, new { categoryId = fuel }));

        var stored = await _api.Transaction(cash, cashLeg);
        Assert.Equal((fuel, "reconciled"), (stored.GetProperty("categoryId").GetGuid(), stored.Str("state")));
    }

    [Fact]
    public async Task A_loan_payments_category_changes_to_the_payment_category_from_a_reconciled_loan_leg_whose_cash_leg_is_open()
    {
        var food = await _api.NewCategory("Rc Loan Leg Food");
        var cash = await _api.CreateAccount("Rc Loan Leg Cash", openingCents: 100000);
        var loan = await _api.CreateAccount("Rc Loan Leg Loan", group: "loan", openingCents: -1000000, loan: Loan);
        var (cashLeg, payment) = await LoanPaymentStoredIn(cash, loan, food, cleared: false);
        var loanLeg = (await _api.Transactions(loan)).EnumerateArray().Single(t => t.Cents("amountCents") == 5000).Id();
        await _api.Ok(Patch(loanLeg, new { cleared = true }));
        await Reconcile(_api, loan);
        // Ticking the loan leg was a hand write, so it took the payment category; store another one again.
        await StoreCategory(cashLeg, food);
        Assert.Equal("uncleared", (await _api.Transaction(cash, cashLeg)).Str("state"));
        var lockBefore = await Lock(loan);

        var edited = await _api.Ok(Patch(loanLeg, new { categoryId = payment }));

        Assert.Equal("reconciled", edited.Str("state"));
        Assert.Equal(payment, (await _api.Transaction(cash, cashLeg)).GetProperty("categoryId").GetGuid());
        Assert.Equal(lockBefore, await Lock(loan));
    }

    // ---- Still refused ----

    [Fact]
    public async Task Every_locked_field_of_a_reconciled_row_is_still_refused_and_nothing_changes()
    {
        var food = await _api.NewCategory("Rc Refused Food");
        var fuel = await _api.NewCategory("Rc Refused Fuel");
        var other = await _api.CreateAccount("Rc Refused Other");
        var (account, row) = await ReconciledPurchase("Rc Refused Cash", food);
        var lockBefore = await Lock(account);
        var before = await Stored(row);

        foreach (var change in new object[]
        {
            new { amountCents = -5000 }, new { date = "2026-11-06" }, new { accountId = other }, new { cleared = false }, new { state = "uncleared" },
            new { cleared = true, categoryId = fuel, memo = "changed" }, new { memo = "changed" }, new { payeeName = "Rc Another Shop" },
            new { payeeName = (string?)null }, new { transferAccountId = other, categoryId = (Guid?)null },
            new { categoryId = fuel, amountCents = -4001 },
        })
            await AssertLockedAsync(Patch(row, change));
        Assert.Equal(Locked, await TestApi.Problem(await _api.Delete($"/api/transactions/{row}"), HttpStatusCode.Conflict));

        var after = await Stored(row);
        Assert.Equal((before.CategoryId, before.Revision, before.Memo, before.PayeeId), (after.CategoryId, after.Revision, after.Memo, after.PayeeId));
        Assert.Equal(0, (await _api.Transactions(other)).GetArrayLength());
        Assert.Equal(lockBefore, await Lock(account));
    }

    [Fact]
    public async Task A_reconciled_row_cannot_lose_its_category()
    {
        var food = await _api.NewCategory("Rc Lose Food");
        var (_, row) = await ReconciledPurchase("Rc Lose Cash", food);

        var detail = await TestApi.Problem(await Patch(row, new { categoryId = (Guid?)null }), HttpStatusCode.Conflict);

        Assert.Equal("This transaction is reconciled, so it needs a category.", detail);
        Assert.Equal(food, (await Stored(row)).CategoryId);
    }

    [Fact]
    public async Task A_reconciled_card_row_still_refuses_a_payment_category()
    {
        var food = await _api.NewCategory("Rc Card Food");
        var card = await _api.CreateAccount("Rc Card", group: "credit");
        var payment = (await _api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        var row = (await _api.CreateTransaction(new { accountId = card, date = "2026-11-05", amountCents = -3000, categoryId = food, cleared = true })).Id();
        await Reconcile(_api, card);

        var detail = await TestApi.Problem(await Patch(row, new { categoryId = payment }), HttpStatusCode.BadRequest);

        Assert.Equal("Rc Card is a payment category. Spending on a card must use a normal category.", detail);
        Assert.Equal(food, (await Stored(row)).CategoryId);
    }

    [Fact]
    public async Task A_reconciled_splits_lines_and_shape_are_still_locked()
    {
        var food = await _api.NewCategory("Rc Split Lock Food");
        var fuel = await _api.NewCategory("Rc Split Lock Fuel");
        var account = await _api.CreateAccount("Rc Split Lock Cash", openingCents: 100000);
        var row = (await _api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-05", amountCents = -9000, cleared = true,
            splits = new[] { new { categoryId = food, amountCents = -2000, memo = "snacks" }, new { categoryId = fuel, amountCents = -7000, memo = "" } },
        })).Id();
        await Reconcile(_api, account);
        var linesBefore = (await LinesOf(row)).Select(l => (l.Id, l.CategoryId, l.AmountCents, l.Memo)).ToList();

        foreach (var splits in new object?[]
        {
            new[] { new { categoryId = food, amountCents = -2000, memo = "snacks" }, new { categoryId = fuel, amountCents = -6000, memo = "" }, new { categoryId = fuel, amountCents = -1000, memo = "" } },
            new[] { new { categoryId = fuel, amountCents = -9000, memo = "" } },
            new[] { new { categoryId = fuel, amountCents = -3000, memo = "snacks" }, new { categoryId = fuel, amountCents = -6000, memo = "" } },
            new[] { new { categoryId = fuel, amountCents = -2000, memo = "treats" }, new { categoryId = fuel, amountCents = -7000, memo = "" } },
        })
            await AssertLockedAsync(Patch(row, new { splits }));
        await AssertLockedAsync(Patch(row, new { splits = (object?)null, categoryId = food }));

        Assert.Equal(linesBefore, (await LinesOf(row)).Select(l => (l.Id, l.CategoryId, l.AmountCents, l.Memo)).ToList());
    }

    [Fact]
    public async Task A_reconciled_plain_row_cannot_become_a_split()
    {
        var food = await _api.NewCategory("Rc Into Split Food");
        var fuel = await _api.NewCategory("Rc Into Split Fuel");
        var (_, row) = await ReconciledPurchase("Rc Into Split Cash", food);

        var splits = new[] { new { categoryId = food, amountCents = -1000, memo = "" }, new { categoryId = fuel, amountCents = -3000, memo = "" } };
        await AssertLockedAsync(Patch(row, new { splits, categoryId = (Guid?)null }));
        Assert.Empty(await LinesOf(row));
    }

    [Fact]
    public async Task A_reconciled_transfer_cannot_become_a_plain_row()
    {
        var food = await _api.NewCategory("Rc Out Of Transfer Food");
        var cash = await _api.CreateAccount("Rc Out Of Transfer Cash", openingCents: 100000);
        var loan = await _api.CreateAccount("Rc Out Of Transfer Loan", group: "loan", openingCents: -1000000, loan: Loan);
        var cashLeg = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -5000, transferAccountId = loan, cleared = true })).Id();
        await Reconcile(_api, cash);

        await AssertLockedAsync(Patch(cashLeg, new { transferAccountId = (Guid?)null, categoryId = food }));
        Assert.Equal(loan, (await Stored(cashLeg)).TransferAccountId);
    }

    [Fact]
    public async Task A_reconciled_card_payment_still_takes_no_category()
    {
        var food = await _api.NewCategory("Rc Payment Food");
        var cash = await _api.CreateAccount("Rc Payment Cash", openingCents: 100000);
        var card = await _api.CreateAccount("Rc Payment Card", group: "credit", openingCents: -9000);
        var cashLeg = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -4000, transferAccountId = card, cleared = true })).Id();
        await Reconcile(_api, cash);

        await TestApi.Problem(await Patch(cashLeg, new { categoryId = food }), HttpStatusCode.BadRequest);
        Assert.Null((await Stored(cashLeg)).CategoryId);
    }

    [Fact]
    public async Task A_reconciled_starting_balance_still_takes_no_category()
    {
        var food = await _api.NewCategory("Rc Start Food");
        var account = await _api.CreateAccount("Rc Start Cash", openingCents: 50000);
        await Reconcile(_api, account);
        var start = (await _api.Transactions(account)).EnumerateArray().Single().Id();

        var detail = await TestApi.Problem(await Patch(start, new { categoryId = food }), HttpStatusCode.Conflict);

        Assert.Equal("A starting balance has only a date, an amount and a memo, so its category cannot be set.", detail);
    }

    // ---- Bulk ----

    [Fact]
    public async Task Bulk_set_category_recategorises_reconciled_plain_rows_and_still_leaves_splits_and_transfers_alone()
    {
        var food = await _api.NewCategory("Rc Bulk Food");
        var fuel = await _api.NewCategory("Rc Bulk Fuel");
        var savings = await _api.CreateAccount("Rc Bulk Savings");
        var (account, reconciled) = await ReconciledPurchase("Rc Bulk Cash", food);
        var split = (await _api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-06", amountCents = -3000, cleared = true,
            splits = new[] { new { categoryId = food, amountCents = -1000 }, new { categoryId = food, amountCents = -2000 } },
        })).Id();
        var transfer = (await _api.CreateTransaction(new { accountId = account, date = "2026-11-06", amountCents = -500, transferAccountId = savings, cleared = true })).Id();
        await Reconcile(_api, account);
        var open = (await _api.CreateTransaction(new { accountId = account, date = "2026-11-07", amountCents = -1500, categoryId = food })).Id();
        var lockBefore = await Lock(account);

        var result = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { reconciled, split, transfer, open }, action = "setCategory", categoryId = fuel }));

        Assert.Equal((2, 0), (result.GetProperty("changed").GetInt32(), result.GetProperty("skippedReconciled").GetInt32()));
        Assert.Equal((fuel, TransactionState.Reconciled), ((await Stored(reconciled)).CategoryId!.Value, (await Stored(reconciled)).State));
        Assert.Equal(fuel, (await Stored(open)).CategoryId);
        Assert.All(await LinesOf(split), l => Assert.Equal(food, l.CategoryId));
        Assert.Null((await Stored(transfer)).CategoryId);
        Assert.Equal(lockBefore, await Lock(account));
    }

    [Fact]
    public async Task Bulk_set_category_refuses_a_payment_category_for_reconciled_card_spending()
    {
        var food = await _api.NewCategory("Rc Bulk Card Food");
        var card = await _api.CreateAccount("Rc Bulk Card", group: "credit");
        var payment = (await _api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        var row = (await _api.CreateTransaction(new { accountId = card, date = "2026-11-05", amountCents = -3000, categoryId = food, cleared = true })).Id();
        await Reconcile(_api, card);

        await TestApi.Problem(await _api.Post("/api/transactions/bulk", new { ids = new[] { row }, action = "setCategory", categoryId = payment }), HttpStatusCode.BadRequest);
        Assert.Equal(food, (await Stored(row)).CategoryId);
    }

    [Fact]
    public async Task Bulk_clear_unclear_and_delete_still_skip_reconciled_rows()
    {
        var food = await _api.NewCategory("Rc Bulk Skip Food");
        var (account, row) = await ReconciledPurchase("Rc Bulk Skip Cash", food);

        foreach (var action in new[] { "clear", "unclear", "delete" })
        {
            var result = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { row }, action }));
            Assert.Equal((0, 1), (result.GetProperty("changed").GetInt32(), result.GetProperty("skippedReconciled").GetInt32()));
        }
        Assert.Equal("reconciled", (await _api.Transaction(account, row)).Str("state"));
    }

    // ---- Budget figures ----

    [Fact]
    public async Task Changing_a_reconciled_rows_category_moves_its_spending_between_categories_in_its_month()
    {
        using var app = new FixedDateApp("2026-11-20");
        var food = await app.Category("Groceries");
        var fuel = await app.Category("Fuel");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000);
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -4000, categoryId = food, cleared = true })).Id();
        await Reconcile(app.Api, cash);
        var before = await app.Month("2026-11");
        Assert.Equal((-4000, 0), (before.Figures(food).Cents("activityCents"), before.Figures(fuel).Cents("activityCents")));

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = fuel }));

        var after = await app.Month("2026-11");
        Assert.Equal((0, -4000), (after.Figures(food).Cents("activityCents"), after.Figures(fuel).Cents("activityCents")));
        Assert.Equal(before.Cents("unallocatedCents"), after.Cents("unallocatedCents"));
    }

    // ---- Undo and redo ----

    private static async Task<(UndoApp App, Guid Cash, Guid Food, Guid Fuel)> UndoHousehold()
    {
        var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var fuel = await app.Api.NewCategory("Fuel");
        return (app, cash, food, fuel);
    }

    [Fact]
    public async Task Changing_a_reconciled_rows_category_undoes_and_redoes_exactly_and_the_row_stays_reconciled()
    {
        var (app, cash, food, fuel) = await UndoHousehold();
        using var _ = app;
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -4520, payeeName = "Corner Grocer", categoryId = food, cleared = true })).Id();
        await Reconcile(app.Api, cash);

        await app.RoundTripAsync(() => app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = fuel })));

        var stored = await app.RowAsync(row);
        Assert.Equal((food, TransactionState.Reconciled), (stored!.CategoryId!.Value, stored.State));
    }

    [Fact]
    public async Task Changing_a_reconciled_splits_line_categories_undoes_and_redoes_exactly()
    {
        var (app, cash, food, fuel) = await UndoHousehold();
        using var _ = app;
        var row = (await app.Api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-12", amountCents = -9000, payeeName = "Servo", cleared = true,
            splits = new[] { new { categoryId = food, amountCents = -2000, memo = "snacks" }, new { categoryId = fuel, amountCents = -7000, memo = "" } },
        })).Id();
        await Reconcile(app.Api, cash);

        await app.RoundTripAsync(() => app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new
        {
            splits = new[] { new { categoryId = fuel, amountCents = -2000, memo = "snacks" }, new { categoryId = food, amountCents = -7000, memo = "" } },
        })));
    }

    [Fact]
    public async Task A_bulk_category_change_over_reconciled_rows_undoes_and_redoes_exactly()
    {
        var (app, cash, food, fuel) = await UndoHousehold();
        using var _ = app;
        var first = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -4520, categoryId = food, cleared = true })).Id();
        var second = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-13", amountCents = -1000, categoryId = food, cleared = true })).Id();
        await Reconcile(app.Api, cash);
        var open = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-14", amountCents = -700, categoryId = food })).Id();

        await app.RoundTripAsync(async () =>
        {
            var result = await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids = new[] { first, second, open }, action = "setCategory", categoryId = fuel }));
            Assert.Equal(3, result.GetProperty("changed").GetInt32());
            return result;
        });

        foreach (var id in new[] { first, second })
            Assert.Equal((food, TransactionState.Reconciled), ((await app.RowAsync(id))!.CategoryId!.Value, (await app.RowAsync(id))!.State));
    }

    // ---- A transfer's category is judged on the stricter state of its two legs ----

    /// <summary>A repayment from cash to a loan (or a payment into a tracking account), its cash leg <paramref name="state"/>, its other leg open.</summary>
    private async Task<(Guid Cash, Guid CashLeg, Guid Other, Guid OtherLeg)> RepaymentWithCashLeg(string name, string state, string group)
    {
        var food = await _api.NewCategory($"{name} Food");
        var cash = await _api.CreateAccount($"{name} Cash", openingCents: 100000);
        var other = group == "loan"
            ? await _api.CreateAccount($"{name} Loan", group: "loan", openingCents: -1000000, loan: Loan)
            : await _api.CreateAccount($"{name} Super", group: "tracking", openingCents: 500000, trackingKind: "super");
        var cashLeg = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -5000, transferAccountId = other, categoryId = food, cleared = true })).Id();
        if (state == "reconciled") await Reconcile(_api, cash);
        var otherLeg = (await _api.Transactions(other)).EnumerateArray().Single(t => t.Cents("amountCents") == 5000).Id();
        Assert.Equal("uncleared", (await _api.Transaction(other, otherLeg)).Str("state"));
        return (cash, cashLeg, other, otherLeg);
    }

    // A loan payment never loses its category by hand (LoanPaymentCategoryTests), so this is a tracking transfer's rule.
    [Theory]
    [InlineData("reconciled", "tracking", "This transaction is reconciled, so it needs a category.")]
    [InlineData("cleared", "tracking", "This transaction is cleared, so it needs a category. Un-clear it before removing its category.")]
    public async Task A_settled_cash_leg_cannot_lose_its_category_through_its_open_other_leg(string state, string group, string words)
    {
        var (cash, cashLeg, _, otherLeg) = await RepaymentWithCashLeg($"Rc Strict {state} {group}", state, group);
        var category = (await Stored(cashLeg)).CategoryId;

        var fromCash = await TestApi.Problem(await Patch(cashLeg, new { categoryId = (Guid?)null }), HttpStatusCode.Conflict);
        var fromOther = await TestApi.Problem(await Patch(otherLeg, new { categoryId = (Guid?)null }), HttpStatusCode.Conflict);

        Assert.Equal(words, fromCash);
        // The open leg's request is refused for its settled other side, and says so.
        Assert.Equal($"The other side of this transfer is {state}, so it needs a category.", fromOther);
        var stored = await _api.Transaction(cash, cashLeg);
        Assert.Equal((category!.Value, state), (stored.GetProperty("categoryId").GetGuid(), stored.Str("state")));
    }

    [Fact]
    public async Task A_loan_payment_with_both_legs_reconciled_takes_the_payment_category_from_either_leg_and_nothing_else()
    {
        var food = await _api.NewCategory("Rc Both Food");
        var cash = await _api.CreateAccount("Rc Both Cash", openingCents: 100000);
        var loan = await _api.CreateAccount("Rc Both Loan", group: "loan", openingCents: -1000000, loan: Loan);
        var (cashLeg, payment) = await LoanPaymentStoredIn(cash, loan, food, cleared: true);
        var loanLeg = (await _api.Transactions(loan)).EnumerateArray().Single(t => t.Cents("amountCents") == 5000).Id();
        await _api.Ok(Patch(loanLeg, new { cleared = true }));
        // Ticking the loan leg was a hand write, so it took the payment category; store another one again.
        await StoreCategory(cashLeg, food);
        await Reconcile(_api, cash);
        await Reconcile(_api, loan);
        var locks = (await Lock(cash), await Lock(loan));
        static object Fixed(Transaction t) => (t.AccountId, t.Date, t.AmountCents, t.Memo, t.State, t.PayeeId, t.TransferAccountId, t.TransferPairId, t.IsIncome);
        var before = (Fixed(await Stored(cashLeg)), Fixed(await Stored(loanLeg)));

        await _api.Ok(Patch(cashLeg, new { categoryId = payment }));
        Assert.Equal(payment, (await Stored(cashLeg)).CategoryId);
        await StoreCategory(cashLeg, food);
        await _api.Ok(Patch(loanLeg, new { categoryId = payment }));
        Assert.Equal(payment, (await Stored(cashLeg)).CategoryId);
        Assert.Null((await Stored(loanLeg)).CategoryId);
        await StoreCategory(cashLeg, food);
        await TestApi.Problem(await Patch(loanLeg, new { categoryId = payment, date = "2026-11-13" }), HttpStatusCode.Conflict);
        await TestApi.Problem(await Patch(cashLeg, new { categoryId = payment, amountCents = -6000 }), HttpStatusCode.Conflict);

        Assert.Equal(food, (await Stored(cashLeg)).CategoryId);
        Assert.Equal(before, (Fixed(await Stored(cashLeg)), Fixed(await Stored(loanLeg))));
        Assert.Equal(locks, (await Lock(cash), await Lock(loan)));
    }

    // ---- The lock is judged on what the write would store ----

    [Fact]
    public async Task The_lock_judges_what_the_write_stores_not_what_the_request_names()
    {
        // Not reachable with valid data: a transfer leg has no payee. One is stored by hand here, so a save that names only
        // the category would also clear the payee, which the lock protects.
        var food = await _api.NewCategory("Rc Result Food");
        var cash = await _api.CreateAccount("Rc Result Cash", openingCents: 100000);
        var loan = await _api.CreateAccount("Rc Result Loan", group: "loan", openingCents: -1000000, loan: Loan);
        var payee = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-01", amountCents = -100, payeeName = "Rc Result Shop", categoryId = food, cleared = true }))
            .GetProperty("payeeId").GetGuid();
        // The loan payment is stored in food, so the payment category is the one change its category may take.
        var (cashLeg, fuel) = await LoanPaymentStoredIn(cash, loan, food, cleared: true);
        await Reconcile(_api, cash);
        await host.WithDbAsync(async db =>
        {
            (await db.Set<Transaction>().SingleAsync(t => t.Id == cashLeg)).PayeeId = payee;
            await db.SaveChangesAsync();
        });

        await AssertLockedAsync(Patch(cashLeg, new { categoryId = fuel }));
        var stored = await Stored(cashLeg);
        Assert.Equal((food, payee), (stored.CategoryId!.Value, stored.PayeeId!.Value));
    }

    [Fact]
    public async Task A_refused_change_to_a_reconciled_row_leaves_no_payee_no_other_leg_and_no_undo_step()
    {
        // Its own database, so the count of undo steps is this test's alone.
        using var own = new FixedDateApp("2026-11-20");
        var api = own.Api;
        var food = await api.NewCategory("Groceries");
        var fuel = await api.NewCategory("Fuel");
        var savings = await api.CreateAccount("Savings");
        var cash = await api.CreateAccount("Everyday", openingCents: 100000);
        var row = (await api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -4000, payeeName = "Corner Shop", categoryId = food, cleared = true })).Id();
        await Reconcile(api, cash);
        var steps = 0;
        await own.WithDbAsync(async db => steps = await db.Set<Budgeting.Api.Undo.UndoStep>().CountAsync());
        Assert.True(steps > 0);

        await AssertLockedAsync(api.Patch($"/api/transactions/{row}", new { categoryId = fuel, payeeName = "Brand New Payee" }));
        await AssertLockedAsync(api.Patch($"/api/transactions/{row}", new { transferAccountId = savings, categoryId = (Guid?)null }));
        await AssertLockedAsync(api.Patch($"/api/transactions/{row}", new { categoryId = fuel, amountCents = -1 }));

        Assert.Empty((await api.Get("/api/payees?query=Brand")).EnumerateArray());
        Assert.Equal(0, (await api.Transactions(savings)).GetArrayLength());
        var after = 0;
        await own.WithDbAsync(async db => after = await db.Set<Budgeting.Api.Undo.UndoStep>().CountAsync());
        Assert.Equal(steps, after);
        Transaction? stored = null;
        await own.WithDbAsync(async db => stored = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == row));
        Assert.Equal(food, stored!.CategoryId);
    }

    [Fact]
    public async Task A_locked_change_that_also_breaks_another_rule_answers_the_locks_words()
    {
        var food = await _api.NewCategory("Rc First Food");
        var fuel = await _api.NewCategory("Rc First Fuel");
        var closed = await _api.CreateAccount("Rc First Closed");
        await _api.Ok(_api.Post($"/api/accounts/{closed}/close", null));
        var (_, row) = await ReconciledPurchase("Rc First Cash", food);

        foreach (var change in new object[]
        {
            // A split with the stored category still set breaks a shape rule (400), as well as the lock.
            new { splits = new[] { new { categoryId = fuel, amountCents = -4000 } } },
            new { accountId = closed },
            new { date = "3001-01-01" },
        })
            await AssertLockedAsync(Patch(row, change));
        Assert.Equal(food, (await Stored(row)).CategoryId);
    }

    /// <summary>
    /// A transfer from cash to a loan (taking its payment category) or a tracking account (in food), both legs open, whose other
    /// leg is then settled and whose cash leg loses its category by a direct write: a row from before the stricter-leg rule.
    /// </summary>
    private async Task<(Guid CashLeg, Guid LoanLeg, Guid Loan)> RepaymentInTheOldHole(string name, string loanState, string group = "loan")
    {
        var food = await _api.NewCategory($"{name} Food");
        var cash = await _api.CreateAccount($"{name} Cash", openingCents: 100000);
        var loan = group == "loan"
            ? await _api.CreateAccount($"{name} Loan", group: "loan", openingCents: -1000000, loan: Loan)
            : await _api.CreateAccount($"{name} Super", group: "tracking", openingCents: 500000, trackingKind: "super");
        var cashLeg = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -5000, transferAccountId = loan, categoryId = group == "loan" ? (Guid?)null : food })).Id();
        var loanLeg = (await _api.Transactions(loan)).EnumerateArray().Single(t => t.Cents("amountCents") == 5000).Id();
        await _api.Ok(Patch(loanLeg, new { cleared = true }));
        if (loanState == "reconciled") await Reconcile(_api, loan);
        await host.WithDbAsync(async db =>
        {
            (await db.Set<Transaction>().SingleAsync(t => t.Id == cashLeg)).CategoryId = null;
            await db.SaveChangesAsync();
        });
        return (cashLeg, loanLeg, loan);
    }

    [Fact]
    public async Task An_edit_of_the_open_leg_of_a_tracking_transfer_without_a_category_names_its_cleared_other_side()
    {
        var (cashLeg, _, _) = await RepaymentInTheOldHole("Rc Hole tracking", "cleared", "tracking");

        var detail = await TestApi.Problem(await Patch(cashLeg, new { memo = "repayment" }), HttpStatusCode.Conflict);

        Assert.Equal("The other side of this transfer is cleared, so it needs a category.", detail);
        Assert.Equal("", (await Stored(cashLeg)).Memo);
    }

    [Theory]
    [InlineData("cleared")]
    [InlineData("reconciled")]
    public async Task An_edit_of_the_open_leg_of_a_loan_payment_without_a_category_gives_it_the_payment_category(string loanState)
    {
        var (cashLeg, _, loan) = await RepaymentInTheOldHole($"Rc Hole {loanState}", loanState);

        await _api.Ok(Patch(cashLeg, new { memo = "repayment" }));

        var stored = await Stored(cashLeg);
        Assert.Equal(((await _api.Account(loan)).GetProperty("paymentCategoryId").GetGuid(), "repayment"), (stored.CategoryId!.Value, stored.Memo));
    }

    [Fact]
    public async Task Redo_of_removing_a_transfers_category_is_refused_once_its_other_leg_is_cleared()
    {
        var (app, cash, food, _) = await UndoHousehold();
        using var _ = app;
        // A tracking transfer: a loan payment never loses its category by hand.
        var loan = await app.Api.CreateAccount("Super", group: "tracking", openingCents: 500000, trackingKind: "super");
        var cashLeg = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -5000, transferAccountId = loan, categoryId = food })).Id();
        var loanLeg = (await app.Api.Transactions(loan)).EnumerateArray().Single(t => t.Cents("amountCents") == 5000).Id();
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{cashLeg}", new { categoryId = (Guid?)null })));
        await app.Undo(step);
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{loanLeg}", new { cleared = true }));

        var detail = await UndoApp.Refused(await app.RedoResponse(step), HttpStatusCode.Conflict, "undo_refused");

        Assert.Equal("This cannot be redone: The other side of this transfer is cleared, so it needs a category.", detail);
        Assert.Equal(food, (await app.RowAsync(cashLeg))!.CategoryId);
    }

    // ---- Bulk and system rows ----

    [Fact]
    public async Task Bulk_set_category_categorises_a_reconciled_balancing_row_and_leaves_a_reconciled_starting_balance_alone()
    {
        var fuel = await _api.NewCategory("Rc Bulk System Fuel");
        var account = await _api.CreateAccount("Rc Bulk System Cash", openingCents: 50000);
        var start = (await _api.Transactions(account)).EnumerateArray().Single().Id();
        await _api.Ok(_api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = 51000, addBalancingTransaction = true }));
        var balancing = (await _api.Transactions(account)).EnumerateArray().Single(t => t.Cents("amountCents") == 1000).Id();
        Assert.True((await Stored(balancing)).IsIncome);

        var result = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { start, balancing }, action = "setCategory", categoryId = fuel }));

        Assert.Equal(1, result.GetProperty("changed").GetInt32());
        var stored = await Stored(balancing);
        Assert.Equal((fuel, false, TransactionState.Reconciled), (stored.CategoryId!.Value, stored.IsIncome, stored.State));
        Assert.Null((await Stored(start)).CategoryId);
    }

    // ---- Undo staleness ----

    [Fact]
    public async Task Undoing_a_category_change_on_a_reconciled_row_is_stale_after_an_unlock()
    {
        var (app, cash, food, fuel) = await UndoHousehold();
        using var _ = app;
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -4520, categoryId = food, cleared = true })).Id();
        await Reconcile(app.Api, cash);
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = fuel })));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { unlock = true }));

        await UndoApp.Refused(await app.UndoResponse(step), HttpStatusCode.Conflict, "undo_stale");
        var stored = await app.RowAsync(row);
        Assert.Equal((fuel, TransactionState.Cleared), (stored!.CategoryId!.Value, stored.State));
    }

    [Fact]
    public async Task Undoing_a_category_change_on_a_reconciled_row_is_stale_after_an_unlock_an_edit_and_a_new_reconcile()
    {
        var (app, cash, food, fuel) = await UndoHousehold();
        using var _ = app;
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -4520, categoryId = food, cleared = true })).Id();
        await Reconcile(app.Api, cash);
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = fuel })));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { unlock = true }));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "edited" }));
        await Reconcile(app.Api, cash);

        await UndoApp.Refused(await app.UndoResponse(step), HttpStatusCode.Conflict, "undo_stale");
        var stored = await app.RowAsync(row);
        Assert.Equal((fuel, TransactionState.Reconciled), (stored!.CategoryId!.Value, stored.State));
    }

    [Fact]
    public async Task A_category_change_on_a_reconciled_row_makes_undoing_the_reconcile_stale_until_it_is_undone()
    {
        var (app, cash, food, fuel) = await UndoHousehold();
        using var _ = app;
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -4520, categoryId = food, cleared = true })).Id();
        var cleared = (await app.Api.Account(cash)).Cents("clearedBalanceCents");
        var reconcile = UndoApp.StepOf(await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = cleared, addBalancingTransaction = false })));
        var change = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = fuel })));

        await UndoApp.Refused(await app.UndoResponse(reconcile), HttpStatusCode.Conflict, "undo_stale");
        await app.Undo(change);
        await app.Undo(reconcile);
        var stored = await app.RowAsync(row);
        Assert.Equal((food, TransactionState.Cleared), (stored!.CategoryId!.Value, stored.State));
    }

    // ---- Import ----

    [Fact]
    public async Task An_import_rerun_leaves_a_reconciled_row_recategorised_here_alone_and_lists_it_as_reconciled_here()
    {
        using var app = new Budgeting.Api.Tests.Import.ImportApp();
        app.X = Budgeting.Api.Tests.Import.ExportBuilder.Household();
        await app.ImportOk();
        Guid cash = Guid.Empty, fun = Guid.Empty, row = Guid.Empty;
        await app.WithDbAsync(async db =>
        {
            cash = (await db.Set<Account>().SingleAsync(a => a.ExternalId == "acct-everyday")).Id;
            fun = (await db.Set<Budgeting.Api.Categories.Category>().SingleAsync(c => c.ExternalId == "cat-fun")).Id;
            row = (await db.Set<Transaction>().SingleAsync(t => t.ImportId == "ynab:tx-bakery")).Id;
        });
        await Reconcile(app.Api, cash);
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = fun }));

        var report = await app.ImportOk();

        Assert.Equal("tx-bakery", Assert.Single(report.Items("left-reconciled-here")).Str("sourceId"));
        Transaction? stored = null;
        await app.WithDbAsync(async db => stored = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == row));
        Assert.Equal((fun, TransactionState.Reconciled), (stored!.CategoryId!.Value, stored.State));
    }
}
