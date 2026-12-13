using System.Net;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Import.Ynab;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>Running the import again (SPEC 4.11, "Running it again"): the source is the master unless a row was edited or reconciled here.</summary>
public class ImportRerunTests
{
    private static async Task<ImportApp> ImportedAsync(Action<ExportBuilder>? before = null)
    {
        var app = new ImportApp();
        app.X = ExportBuilder.Household();
        before?.Invoke(app.X);
        await app.ImportOk();
        return app;
    }

    private static async Task<Transaction?> RowAsync(ImportApp app, string sourceId)
    {
        Transaction? row = null;
        await app.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleOrDefaultAsync(t => t.ImportId == "ynab:" + sourceId));
        return row;
    }

    /// <summary>
    /// Puts a plain loan row back as an import before 1 December 2026 left it: Uncleared and waiting, with the hash of
    /// that, so it reads as untouched here.
    /// </summary>
    private static async Task AsAnOlderImportLeftItAsync(ImportApp app, string sourceId)
    {
        await app.WithDbAsync(async db =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.ImportId == "ynab:" + sourceId);
            row.State = TransactionState.Uncleared;
            row.NeedsApproval = true;
            row.ImportHash = ImportHashing.Compute(row, []);
            await db.SaveChangesAsync();
        });
    }

    private static void WithLoanInterest(ExportBuilder x) => x.Tx("acct-loan", -18_000, "2026-11-15", payee: "Interest", id: "tx-loan-interest");

    [Fact]
    public async Task An_untouched_loan_row_an_older_import_left_waiting_for_a_category_is_brought_to_the_sources_state()
    {
        using var app = await ImportedAsync(WithLoanInterest);
        await AsAnOlderImportLeftItAsync(app, "tx-loan-interest");

        var report = await app.ImportOk();

        Assert.Equal(1, report.Count("transactions", "updated"));
        Assert.Equal(0, report.Count("transactions", "leftAlone"));
        var row = (await RowAsync(app, "tx-loan-interest"))!;
        Assert.Equal((TransactionState.Cleared, false, (Guid?)null), (row.State, row.NeedsApproval, row.CategoryId));
        AssertNothingPlannedOrListed(await app.PreviewOk());
    }

    [Fact]
    public async Task A_loan_row_ticked_here_that_now_equals_the_source_is_neither_written_nor_listed()
    {
        using var app = await ImportedAsync(WithLoanInterest);
        await AsAnOlderImportLeftItAsync(app, "tx-loan-interest");
        var id = (await RowAsync(app, "tx-loan-interest"))!.Id;
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{id}", new { state = "cleared" }));

        AssertNothingPlannedOrListed(await app.PreviewOk());
    }

    /// <summary>
    /// A later run numbers a new "Removed category" above the highest number any category in the budget already has, not by
    /// how many the group holds: one moved out of the group must not let the next run repeat a number still in use.
    /// </summary>
    [Fact]
    public async Task A_removed_category_made_on_a_later_run_takes_a_number_above_the_highest_in_the_budget()
    {
        using var app = await ImportedAsync(x => x.Tx("acct-everyday", -700, "2026-11-13", payee: "Kiosk", categoryId: "cat-gone-two", id: "tx-gone-two"));
        Guid spending = Guid.Empty, first = Guid.Empty;
        await app.WithDbAsync(async db =>
        {
            var removed = await db.Set<Category>().Where(c => c.Name.StartsWith("Removed category")).ToListAsync();
            Assert.Equal(["Removed category 1", "Removed category 2"], removed.Select(c => c.Name).Order(StringComparer.Ordinal));
            // The highest one moved out of the group: the number is taken over the whole budget, not the group.
            first = removed.Single(c => c.Name == "Removed category 2").Id;
            spending = (await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-groceries")).GroupId;
        });
        await app.Api.Ok(app.Api.Patch($"/api/categories/{first}", new { groupId = spending }));
        app.X.Tx("acct-everyday", -800, "2026-11-14", payee: "Kiosk", categoryId: "cat-gone-three", id: "tx-gone-three");

        await app.ImportOk();

        await app.WithDbAsync(async db => Assert.Equal("Removed category 3",
            (await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-gone-three")).Name));
    }

    /// <summary>A category a person named "Removed category" with the largest whole number does not overflow the next one.</summary>
    [Fact]
    public async Task A_removed_category_after_one_named_with_the_largest_number_takes_the_next_number_without_overflowing()
    {
        using var app = await ImportedAsync();
        Guid removed = Guid.Empty;
        await app.WithDbAsync(async db => removed = (await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-gone")).Id);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{removed}", new { name = "Removed category 2147483647" }));
        app.X.Tx("acct-everyday", -800, "2026-11-14", payee: "Kiosk", categoryId: "cat-gone-big", id: "tx-gone-big");

        await app.ImportOk();

        await app.WithDbAsync(async db => Assert.Equal("Removed category 2147483648",
            (await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-gone-big")).Name));
    }

    /// <summary>A number far beyond any whole-number type is still counted, so the next run never makes a name twice.</summary>
    [Fact]
    public async Task A_removed_category_after_one_named_with_a_very_long_number_takes_the_next_and_a_later_run_counts_it()
    {
        using var app = await ImportedAsync();
        Guid removed = Guid.Empty;
        await app.WithDbAsync(async db => removed = (await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-gone")).Id);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{removed}", new { name = "Removed category 99999999999999999999999" }));
        app.X.Tx("acct-everyday", -800, "2026-11-14", payee: "Kiosk", categoryId: "cat-gone-long", id: "tx-gone-long");
        await app.ImportOk();
        app.X.Tx("acct-everyday", -900, "2026-11-15", payee: "Kiosk", categoryId: "cat-gone-longer", id: "tx-gone-longer");
        await app.ImportOk();

        await app.WithDbAsync(async db =>
        {
            Assert.Equal("Removed category 100000000000000000000000", (await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-gone-long")).Name);
            Assert.Equal("Removed category 100000000000000000000001", (await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-gone-longer")).Name);
        });
    }

    /// <summary>Closes the loan straight in the database: its balance is not zero, which a close by hand refuses.</summary>
    private static Task CloseLoanHereAsync(ImportApp app) => app.WithDbAsync(async db =>
    {
        var loan = await db.Set<Account>().SingleAsync(a => a.ExternalId == "acct-loan");
        loan.IsClosed = true;
        await db.SaveChangesAsync();
    });

    /// <summary>
    /// A loan closed here keeps a row an older import left waiting for a category it no longer needs. Nothing is written to
    /// a closed account, so a re-run neither plans nor lists it, rather than listing it as skipped on every run.
    /// </summary>
    [Fact]
    public async Task A_loan_row_an_older_import_left_waiting_on_a_loan_closed_here_is_neither_written_nor_listed_on_a_rerun()
    {
        using var app = await ImportedAsync(WithLoanInterest);
        await AsAnOlderImportLeftItAsync(app, "tx-loan-interest");
        await CloseLoanHereAsync(app);
        var before = (await RowAsync(app, "tx-loan-interest"))!;

        AssertNothingPlannedOrListed(await app.PreviewOk());
        AssertNothingPlannedOrListed(await app.ImportOk());
        var after = (await RowAsync(app, "tx-loan-interest"))!;
        Assert.Equal((TransactionState.Uncleared, true, before.Revision), (after.State, after.NeedsApproval, after.Revision));
    }

    /// <summary>The exemption is for that difference alone: a closed loan's row the source changed in another field is still listed as skipped.</summary>
    [Fact]
    public async Task A_waiting_loan_row_on_a_loan_closed_here_that_the_source_changed_otherwise_is_still_listed_as_skipped()
    {
        using var app = await ImportedAsync(WithLoanInterest);
        await AsAnOlderImportLeftItAsync(app, "tx-loan-interest");
        await CloseLoanHereAsync(app);
        app.X.Set("tx-loan-interest", nameof(YnabTransaction.Memo), "changed in the source");

        var report = await app.PreviewOk();

        Assert.Contains(report.Items("skipped-account-closed-here"), i => i.Str("sourceId") == "tx-loan-interest");
    }

    [Fact]
    public async Task A_reconciled_loan_row_with_no_category_is_left_untouched_and_unlisted()
    {
        using var app = await ImportedAsync(WithLoanInterest);
        await app.WithDbAsync(async db =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.ImportId == "ynab:tx-loan-interest");
            row.State = TransactionState.Reconciled;
            row.NeedsApproval = false;
            await db.SaveChangesAsync();
        });
        var before = (await RowAsync(app, "tx-loan-interest"))!;

        AssertNothingPlannedOrListed(await app.PreviewOk());
        await app.ImportOk();
        var after = (await RowAsync(app, "tx-loan-interest"))!;
        Assert.Equal((TransactionState.Reconciled, before.Revision), (after.State, after.Revision));
    }

    private static async Task<Guid> AccountAsync(ImportApp app, string externalId)
    {
        var id = Guid.Empty;
        await app.WithDbAsync(async db => id = (await db.Set<Account>().SingleAsync(a => a.ExternalId == externalId)).Id);
        return id;
    }

    private static async Task<int> TombstonesAsync(ImportApp app)
    {
        var n = 0;
        await app.WithDbAsync(async db => n = await db.Set<ImportTombstone>().CountAsync());
        return n;
    }

    [Fact]
    public async Task A_transfer_whose_legs_share_a_pair_id_but_do_not_mirror_is_left_with_a_note_not_a_stop()
    {
        // Owner, 5 December 2026 (TransferLegs): the far leg here moved a day while staying untouched by the import's measure,
        // so the two rows share a pair id but neither is the other's leg; both are lone. The planner judges "paired" by the one
        // rule, so it never plans an update the writer refuses ("already part of another transfer"): each side is left as it is
        // with a note instead of a stop, and the far leg is never mirrored back.
        using var app = await ImportedAsync();
        var cashSide = SideId(app.X, "acct-everyday", "acct-savings");
        var savingsSide = SideId(app.X, "acct-savings", "acct-everyday");
        DateOnly moved = default;
        await app.WithDbAsync(async db =>
        {
            var far = await db.Set<Transaction>().SingleAsync(t => t.ImportId == "ynab:" + savingsSide);
            far.Date = far.Date.AddDays(1);
            moved = far.Date;
            far.ImportHash = ImportHashing.Compute(far, []);
            await db.SaveChangesAsync();
        });
        app.X.Set(cashSide, nameof(YnabTransaction.Memo), "Changed in the source");

        var report = await app.ImportOk();

        // Each side is left as it is here, listed with why; nothing stops and nothing is written to either. Neither row has an
        // other leg (TransferLegs.PartnerOf), so neither is taken for the other's former leg: each is a transfer here the import
        // cannot undo.
        Assert.Equal(2, report.Items("left-edited-here").Count(i => i.Str("text")!.Contains("it is a transfer here that the import cannot undo")));
        Assert.Equal(0, report.Count("transactions", "updated"));
        Assert.Equal(moved, (await RowAsync(app, savingsSide))!.Date);
    }

    private static string SideId(ExportBuilder x, string account, string otherAccount) =>
        x.Transactions.Single(t => t.AccountId == account && t.TransferAccountId == otherAccount).Id!;

    private static void AssertNothingPlannedOrListed(JsonElement report)
    {
        Assert.Empty(report.GetProperty("items").EnumerateArray());
        foreach (var kind in new[] { "accounts", "categoryGroups", "categories", "transactions", "allocations" })
            foreach (var what in new[] { "created", "updated", "deleted", "leftAlone" })
                Assert.True(report.Count(kind, what) == 0, $"{kind} {what}: {report.Count(kind, what)}");
    }

    [Fact]
    public async Task An_unchanged_rerun_with_an_account_closed_after_import_lists_nothing_and_plans_nothing()
    {
        using var app = await ImportedAsync(x =>
        {
            var old = x.Account("Old Closed", closed: true, id: "acct-closed");
            x.Tx(old, 2_000, "2026-02-01", payee: "Refund Desk", categoryId: "cat-fun", id: "tx-closed-refund");
            x.Transfer(old, "acct-everyday", -2_000, "2026-03-01", fromCleared: "cleared", toCleared: "cleared");
        });
        Assert.True((await app.Api.Account(await AccountAsync(app, "acct-closed"))).GetProperty("isClosed").GetBoolean());

        AssertNothingPlannedOrListed(await app.PreviewOk());
    }

    [Fact]
    public async Task A_gone_transfer_whose_other_account_is_left_out_of_the_export_deletes_nothing_in_that_account()
    {
        using var app = await ImportedAsync();
        var savings = await AccountAsync(app, "acct-savings");
        var cashSide = SideId(app.X, "acct-everyday", "acct-savings");
        app.X.Accounts.RemoveAll(a => a.Id == "acct-savings");
        app.X.Transactions.RemoveAll(t => t.AccountId == "acct-savings" || t.Id == cashSide);

        var report = await app.ImportOk();

        Assert.Equal(0, report.Count("transactions", "deleted"));
        Assert.Contains(report.Items("gone-other-side-not-in-export"), i => i.Str("sourceId") == cashSide);
        Assert.Equal(50_000, (await app.Api.Account(savings)).Cents("balanceCents"));
        Assert.NotNull(await RowAsync(app, cashSide));
    }

    /// <summary>The same budget with every account and transaction id reissued by the source.</summary>
    private static void ReissueIds(ExportBuilder x, bool accountsToo = true)
    {
        static string New(string? id) => "re-" + id;
        var accounts = accountsToo ? x.Accounts.Select(a => a.Id!).ToHashSet() : [];
        void SetAll(object target, params string[] properties)
        {
            foreach (var p in properties)
            {
                var prop = target.GetType().GetProperty(p)!;
                if (prop.GetValue(target) is string value && (accounts.Contains(value) || p is "Id" or "TransactionId" or "TransferTransactionId"))
                    prop.SetValue(target, New(value));
            }
        }
        if (accountsToo) foreach (var a in x.Accounts) SetAll(a, "Id");
        foreach (var t in x.Transactions) SetAll(t, "Id", "AccountId", "TransferAccountId", "TransferTransactionId");
        foreach (var s in x.Subtransactions) SetAll(s, "Id", "TransactionId", "TransferAccountId");
        foreach (var p in x.Payees.Where(p => p.TransferAccountId is not null)) SetAll(p, "TransferAccountId");
    }

    [Fact]
    public async Task An_export_whose_account_and_transaction_ids_were_all_reissued_is_refused()
    {
        using var app = await ImportedAsync();
        var before = await app.DumpAsync();
        ReissueIds(app.X);
        var response = await app.Preview();
        Assert.Contains("none of the accounts imported here is in the export", await TestApi.Problem(response, HttpStatusCode.Conflict));
        Assert.Equal(before, await app.DumpAsync());
    }

    [Fact]
    public async Task An_export_whose_transaction_ids_were_reissued_on_accounts_still_there_is_refused()
    {
        using var app = await ImportedAsync();
        var before = await app.DumpAsync();
        ReissueIds(app.X, accountsToo: false);
        var detail = await TestApi.Problem(await app.Preview(), HttpStatusCode.Conflict);
        Assert.Contains("transactions already imported here", detail);
        Assert.Equal(before, await app.DumpAsync());
    }

    [Fact]
    public async Task An_account_holding_most_of_the_history_left_out_of_the_export_does_not_stop_the_rerun_and_loses_nothing()
    {
        using var app = await ImportedAsync(x =>
        {
            var old = x.Account("Old History", id: "acct-old-history");
            for (var i = 1; i <= 25; i++) x.Tx(old, -100 * i, $"2025-{(i % 12) + 1:D2}-10", payee: "Old Shop", categoryId: "cat-fun", id: $"tx-old-{i}");
        });
        var old = await AccountAsync(app, "acct-old-history");
        var oldRows = (await app.Api.Transactions(old)).GetArrayLength();
        var oldBalance = (await app.Api.Account(old)).Cents("balanceCents");
        Assert.Equal(25, oldRows);
        app.X.Accounts.RemoveAll(a => a.Id == "acct-old-history");
        app.X.Transactions.RemoveAll(t => t.AccountId == "acct-old-history");

        var report = await app.ImportOk();

        Assert.Equal(0, report.Count("transactions", "deleted"));
        Assert.Equal(oldRows, (await app.Api.Transactions(old)).GetArrayLength());
        Assert.Equal(oldBalance, (await app.Api.Account(old)).Cents("balanceCents"));
    }

    [Fact]
    public async Task An_imported_account_with_no_rows_left_out_of_the_export_does_not_stop_the_rerun()
    {
        using var app = await ImportedAsync(x => x.Account("Emptied", id: "acct-emptied"));
        app.X.Accounts.RemoveAll(a => a.Id == "acct-emptied");
        await app.PreviewOk();
    }

    [Fact]
    public async Task When_the_only_imported_account_held_no_rows_new_accounts_in_the_export_do_not_stop_the_rerun()
    {
        using var app = new ImportApp();
        app.X.Account("Old Empty", id: "acct-old-empty");
        await app.ImportOk();
        app.X.Accounts.RemoveAll(a => a.Id == "acct-old-empty");
        var cash = app.X.Account("New Everyday", id: "acct-new-everyday");
        app.X.Tx(cash, 1_000, "2026-11-10", payee: "Employer", categoryId: app.X.Internals().Inflow, id: "tx-new-pay");

        var report = await app.PreviewOk();

        Assert.Equal((1, 1), (report.Count("accounts", "created"), report.Count("transactions", "created")));
    }

    [Fact]
    public async Task A_tracking_account_whose_source_balance_drifted_from_its_valuation_is_listed_and_nothing_is_written()
    {
        using var app = await ImportedAsync();
        var house = await AccountAsync(app, "acct-house");
        app.X.Set("tx-house-start", nameof(YnabTransaction.Amount), 61_000_000_0L);

        var report = await app.ImportOk();

        var item = Assert.Single(report.Items());
        Assert.Equal(("tracking-valuation-differs", "acct-house"), (item.Str("code"), item.Str("sourceId")));
        Assert.Contains("$610,000.00", item.Str("text"));
        Assert.Contains("$600,000.00", item.Str("text"));
        Assert.Equal(0, report.Count("transactions", "created") + report.Count("transactions", "updated") + report.Count("accounts", "created"));
        Assert.Equal(60_000_000, (await app.Api.Account(house)).Cents("balanceCents"));
        Assert.Equal(1, (await app.Api.Get($"/api/accounts/{house}/valuations")).GetProperty("valuations").GetArrayLength());
    }

    [Fact]
    public async Task A_tracking_accounts_latest_valuation_is_the_one_with_the_greatest_id_on_its_latest_date()
    {
        using var app = await ImportedAsync();
        var house = await AccountAsync(app, "acct-house");
        // Two valuations on one later date, the one with the smaller id stored first: the greatest id is the value
        // (AccountBalances.Latest, the rule the side panel and the reports use), and it agrees with the source.
        await app.WithDbAsync(async db =>
        {
            db.Add(new Valuation { Id = new Guid("00000000-0000-0000-0000-000000000001"), AccountId = house, Date = new DateOnly(2099, 1, 1), AmountCents = 1_000 });
            await db.SaveChangesAsync();
            db.Add(new Valuation { Id = new Guid("ffffffff-0000-0000-0000-000000000001"), AccountId = house, Date = new DateOnly(2099, 1, 1), AmountCents = 60_000_000 });
            await db.SaveChangesAsync();
        });

        var report = await app.PreviewOk();

        Assert.Empty(report.Items("tracking-valuation-differs"));
        Assert.Equal(60_000_000, (await app.Api.Account(house)).Cents("balanceCents"));
    }

    [Fact]
    public async Task A_row_edited_here_is_left_and_listed_with_what_differs_and_the_balance_difference_is_explained()
    {
        using var app = await ImportedAsync();
        var bakery = (await RowAsync(app, "tx-bakery"))!;
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{bakery.Id}", new { memo = "my own note" }));
        app.X.Set("tx-bakery", nameof(YnabTransaction.Amount), -3_400_0L);

        var report = await app.ImportOk();

        var item = Assert.Single(report.Items("left-edited-here"));
        Assert.Equal("tx-bakery", item.Str("sourceId"));
        Assert.Contains("amount", item.Str("text"));
        Assert.Equal(1, report.Count("transactions", "leftAlone"));
        var row = (await RowAsync(app, "tx-bakery"))!;
        Assert.Equal(("my own note", -3_300L), (row.Memo, row.AmountCents));
        var balance = report.Balance("Everyday");
        Assert.Equal(100, balance.Cents("hereCents") - balance.Cents("sourceCents"));
        Assert.Contains(balance.GetProperty("causes").EnumerateArray(), c => c.GetString() == "1 transaction changed here");
    }

    [Fact]
    public async Task A_row_reconciled_here_is_left_and_listed()
    {
        using var app = await ImportedAsync();
        var cash = await AccountAsync(app, "acct-everyday");
        var cleared = (await app.Api.Account(cash)).Cents("clearedBalanceCents");
        await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = cleared }));
        app.X.Set("tx-bakery", nameof(YnabTransaction.Memo), "changed in the source");

        var report = await app.ImportOk();

        Assert.Equal("tx-bakery", Assert.Single(report.Items("left-reconciled-here")).Str("sourceId"));
        var row = (await RowAsync(app, "tx-bakery"))!;
        Assert.Equal((TransactionState.Reconciled, "bread"), (row.State, row.Memo));
    }

    [Fact]
    public async Task A_row_moving_to_reconciled_in_the_source_is_an_ordinary_update()
    {
        using var app = await ImportedAsync();
        app.X.Set("tx-bakery", nameof(YnabTransaction.Cleared), "reconciled");
        var report = await app.ImportOk();
        Assert.Equal(1, report.Count("transactions", "updated"));
        Assert.Equal(TransactionState.Reconciled, (await RowAsync(app, "tx-bakery"))!.State);
    }

    [Fact]
    public async Task A_transfer_with_one_leg_edited_here_is_left_as_a_pair()
    {
        using var app = await ImportedAsync();
        var savingsSide = SideId(app.X, "acct-savings", "acct-everyday");
        var cashSide = SideId(app.X, "acct-everyday", "acct-savings");
        var leg = (await RowAsync(app, savingsSide))!;
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{leg.Id}", new { memo = "edited leg" }));
        app.X.Set(cashSide, nameof(YnabTransaction.Amount), -51_000_0L);
        app.X.Set(savingsSide, nameof(YnabTransaction.Amount), 51_000_0L);

        var report = await app.ImportOk();

        Assert.Single(report.Items("left-edited-here"));
        Assert.Equal((-50_000L, 50_000L), ((await RowAsync(app, cashSide))!.AmountCents, (await RowAsync(app, savingsSide))!.AmountCents));
    }

    [Fact]
    public async Task A_row_gone_from_the_source_is_deleted_only_when_untouched_and_leaves_no_tombstone()
    {
        using var app = await ImportedAsync();
        var kept = (await RowAsync(app, "tx-removed-category"))!;
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{kept.Id}", new { memo = "keep me" }));
        app.X.Transactions.RemoveAll(t => t.Id is "tx-bakery" or "tx-removed-category");

        var preview = await app.PreviewOk();
        Assert.Equal(1, preview.Count("transactions", "deleted"));
        Assert.Equal("tx-removed-category", Assert.Single(preview.Items("gone-edited-here")).Str("sourceId"));
        await app.Api.Ok(app.Apply(preview.Str("planHash")!));

        Assert.Null(await RowAsync(app, "tx-bakery"));
        Assert.Equal("keep me", (await RowAsync(app, "tx-removed-category"))!.Memo);
        Assert.Equal(0, await TombstonesAsync(app));
    }

    [Fact]
    public async Task A_row_deleted_here_never_returns()
    {
        using var app = await ImportedAsync();
        await app.Api.Ok(app.Api.Delete($"/api/transactions/{(await RowAsync(app, "tx-bakery"))!.Id}"));

        var report = await app.ImportOk();

        Assert.Equal(0, report.Count("transactions", "created"));
        Assert.Null(await RowAsync(app, "tx-bakery"));
        Assert.Contains(report.Balance("Everyday").GetProperty("causes").EnumerateArray(), c => c.GetString() == "1 transaction deleted here");
    }

    [Fact]
    public async Task A_rerun_after_a_local_delete_an_amount_edit_and_a_reconcile_with_a_balancing_row_still_runs_with_the_difference_explained()
    {
        using var app = await ImportedAsync();
        var cash = await AccountAsync(app, "acct-everyday");
        await app.Api.Ok(app.Api.Delete($"/api/transactions/{(await RowAsync(app, "tx-bakery"))!.Id}"));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{(await RowAsync(app, "tx-cinema"))!.Id}", new { amountCents = -2_500 }));
        var cleared = (await app.Api.Account(cash)).Cents("clearedBalanceCents");
        await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = cleared + 700, addBalancingTransaction = true }));

        var report = await app.ImportOk();

        var everyday = report.Balance("Everyday");
        Assert.NotEqual(everyday.Cents("sourceCents"), everyday.Cents("hereCents"));
        var causes = everyday.GetProperty("causes").EnumerateArray().Select(c => c.GetString()).ToList();
        Assert.Contains("1 transaction deleted here", causes);
        Assert.Contains("1 transaction added here", causes);
        var visa = report.Balance("Visa");
        Assert.Contains("1 transaction changed here", visa.GetProperty("causes").EnumerateArray().Select(c => c.GetString()));
    }

    [Fact]
    public async Task An_account_missing_from_the_export_loses_nothing()
    {
        using var app = await ImportedAsync();
        var savings = await AccountAsync(app, "acct-savings");
        var before = (await app.Api.Transactions(savings)).GetArrayLength();
        app.X.Accounts.RemoveAll(a => a.Id == "acct-savings");
        app.X.Transactions.RemoveAll(t => t.AccountId == "acct-savings");

        var report = await app.ImportOk();

        Assert.Contains(report.Items("account-not-in-export"), i => i.Str("sourceId") == "acct-savings");
        Assert.Equal(0, report.Count("transactions", "deleted"));
        Assert.Equal(before, (await app.Api.Transactions(savings)).GetArrayLength());
        Assert.Equal(50_000, (await app.Api.Account(savings)).Cents("balanceCents"));
    }

    [Fact]
    public async Task An_empty_export_deletes_nothing()
    {
        using var app = await ImportedAsync();
        app.X.Transactions.Clear();
        app.X.Subtransactions.Clear();
        var report = await app.ImportOk();
        Assert.Equal((0, 0), (report.Count("transactions", "deleted"), report.Count("transactions", "updated")));
        Assert.NotNull(await RowAsync(app, "tx-bakery"));
    }

    [Fact]
    public async Task An_export_with_fewer_than_half_of_the_ids_already_here_is_refused()
    {
        using var app = await ImportedAsync();
        app.X.Transactions.RemoveAll(t => t.Id is not ("tx-pay" or "tx-bakery"));
        app.X.Subtransactions.Clear();
        var response = await app.Preview();
        Assert.Contains("does not look like the same budget", await TestApi.Problem(response, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Allocations_are_untouched_without_the_option_and_replaced_with_it()
    {
        using var app = await ImportedAsync();
        Guid groceries = Guid.Empty, fun = Guid.Empty;
        await app.WithDbAsync(async db =>
        {
            groceries = (await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-groceries")).Id;
            fun = (await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-fun")).Id;
        });
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-10/categories/{fun}", new { allocatedCents = 1_000 }));
        app.X.Months.Clear();
        app.X.Month("2026-11-01", (app.X.Categories.Single(c => c.Id == "cat-groceries").Id!, 35_000), ("cat-fun", 5_000));

        await app.ImportOk();
        Assert.Equal((30_000L, 1_000L), (await AllocationAsync(app, 202611, groceries), await AllocationAsync(app, 202610, fun)));

        var replaced = await app.ImportOk(replaceAllocations: true);
        Assert.Equal((1, 1), (replaced.Count("allocations", "created"), replaced.Count("allocations", "deleted")));
        Assert.Equal((35_000L, 0L, 5_000L),
            (await AllocationAsync(app, 202611, groceries), await AllocationAsync(app, 202610, fun), await AllocationAsync(app, 202611, fun)));
    }

    private static async Task<long> AllocationAsync(ImportApp app, int month, Guid category)
    {
        long cents = 0;
        await app.WithDbAsync(async db => cents = (await db.Set<Allocation>().SingleOrDefaultAsync(a => a.Month == month && a.CategoryId == category))?.AmountCents ?? 0);
        return cents;
    }

    [Fact]
    public async Task A_category_deleted_here_returns_only_when_a_row_needs_it()
    {
        using var app = await ImportedAsync(x => x.Category(x.Groups.Single(g => g.Name == "Spending").Id!, "Hobbies", id: "cat-hobbies"));
        Guid hobbies = Guid.Empty;
        await app.WithDbAsync(async db => hobbies = (await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-hobbies")).Id);
        await app.Api.Ok(app.Api.Delete($"/api/categories/{hobbies}"));

        var quiet = await app.ImportOk();
        Assert.Equal(0, quiet.Count("categories", "created"));
        Assert.Contains(quiet.Items("category-not-created"), i => i.Str("sourceId") == "cat-hobbies");

        app.X.Tx("acct-everyday", -1_200, "2026-11-14", payee: "Craft Shop", categoryId: "cat-hobbies", id: "tx-hobby");
        var needed = await app.ImportOk();
        Assert.Equal(1, needed.Count("categories", "created"));
        await app.WithDbAsync(async db =>
        {
            var again = await db.Set<Category>().SingleAsync(c => c.ExternalId == "cat-hobbies");
            Assert.Equal(again.Id, (await db.Set<Transaction>().SingleAsync(t => t.ImportId == "ynab:tx-hobby")).CategoryId);
        });
    }

    [Fact]
    public async Task An_account_closed_here_has_its_new_rows_skipped_and_a_transfer_with_it_lands_as_a_plain_row()
    {
        using var app = await ImportedAsync(x => x.Account("Old Cash", id: "acct-old"));
        var old = await AccountAsync(app, "acct-old");
        await app.Api.Ok(app.Api.Post($"/api/accounts/{old}/close", null));
        app.X.Tx("acct-old", -300, "2026-11-14", payee: "Someone", categoryId: "cat-fun", id: "tx-old");
        var (fromOld, toCash) = app.X.Transfer("acct-old", "acct-everyday", -1_000, "2026-11-15");

        var report = await app.ImportOk();

        Assert.Contains(report.Items("skipped-account-closed-here"), i => i.Str("sourceId") == "tx-old");
        Assert.Contains(report.Items("skipped-account-closed-here"), i => i.Str("sourceId") == fromOld);
        Assert.Null(await RowAsync(app, "tx-old"));
        var plain = (await RowAsync(app, toCash))!;
        Assert.Equal(((Guid?)null, TransactionState.Uncleared, true), (plain.TransferAccountId, plain.State, plain.NeedsApproval));
        Assert.Equal(0, (await app.Api.Account(old)).Cents("balanceCents"));
    }

    [Fact]
    public async Task A_plain_row_that_becomes_a_transfer_after_its_closed_account_is_reopened_is_counted_once()
    {
        using var app = await ImportedAsync(x =>
        {
            x.Account("Holiday Fund", "savings", id: "acct-holiday");
            x.Tx("acct-everyday", -2_000, "2026-11-13", payee: "Travel Agent", categoryId: "cat-fun", id: "tx-move");
        });
        var holiday = await AccountAsync(app, "acct-holiday");
        var cash = await AccountAsync(app, "acct-everyday");
        await app.Api.Ok(app.Api.Post($"/api/accounts/{holiday}/close", null));

        // The source turns the row into a transfer to the holiday fund.
        app.X.Set("tx-move", nameof(YnabTransaction.CategoryId), null);
        app.X.Set("tx-move", nameof(YnabTransaction.PayeeId), "tp-acct-holiday");
        app.X.Set("tx-move", nameof(YnabTransaction.TransferAccountId), "acct-holiday");
        app.X.Set("tx-move", nameof(YnabTransaction.TransferTransactionId), "tx-move-other");
        app.X.Transactions.Add(new YnabTransaction
        {
            Id = "tx-move-other", AccountId = "acct-holiday", Amount = 2_000_0, Date = "2026-11-13", Cleared = "uncleared", Approved = true,
            PayeeId = "tp-acct-everyday", TransferAccountId = "acct-everyday", TransferTransactionId = "tx-move", Deleted = false,
        });

        var whileClosed = await app.ImportOk();
        Assert.Contains(whileClosed.Items("skipped-account-closed-here"), i => i.Str("sourceId") == "tx-move-other");
        Assert.Null((await RowAsync(app, "tx-move"))!.TransferAccountId);

        await app.Api.Ok(app.Api.Post($"/api/accounts/{holiday}/reopen", null));
        var reopened = await app.ImportOk();
        Assert.Equal(1, reopened.Count("transactions", "updated"));

        var move = (await RowAsync(app, "tx-move"))!;
        var other = (await RowAsync(app, "tx-move-other"))!;
        Assert.Equal((holiday, cash), (move.TransferAccountId, other.TransferAccountId));
        Assert.Equal(move.TransferPairId, other.TransferPairId);
        Assert.Equal(2_000, (await app.Api.Account(holiday)).Cents("balanceCents"));
        foreach (var balance in reopened.GetProperty("balances").EnumerateArray())
            Assert.Equal(balance.Cents("sourceCents"), balance.Cents("hereCents"));
        var again = await app.PreviewOk();
        Assert.Equal((0, 0, 0), (again.Count("transactions", "created"), again.Count("transactions", "updated"), again.Count("transactions", "deleted")));
    }

    [Fact]
    public async Task A_transfer_that_becomes_a_plain_row_drops_its_other_leg_with_no_tombstone()
    {
        using var app = await ImportedAsync();
        var cashSide = SideId(app.X, "acct-everyday", "acct-savings");
        var savingsSide = SideId(app.X, "acct-savings", "acct-everyday");
        app.X.Set(cashSide, nameof(YnabTransaction.TransferAccountId), null);
        app.X.Set(cashSide, nameof(YnabTransaction.TransferTransactionId), null);
        app.X.Set(cashSide, nameof(YnabTransaction.PayeeId), app.X.Payee("Travel Agent"));
        app.X.Set(cashSide, nameof(YnabTransaction.CategoryId), "cat-fun");
        app.X.Transactions.RemoveAll(t => t.Id == savingsSide);

        var report = await app.ImportOk();

        Assert.Equal(1, report.Count("transactions", "updated"));
        var plain = (await RowAsync(app, cashSide))!;
        Assert.Equal(((Guid?)null, (Guid?)null), (plain.TransferAccountId, plain.TransferPairId));
        Assert.Null(await RowAsync(app, savingsSide));
        Assert.Equal(0, await TombstonesAsync(app));
        foreach (var balance in report.GetProperty("balances").EnumerateArray())
            Assert.Equal(balance.Cents("sourceCents"), balance.Cents("hereCents"));
    }

    [Fact]
    public async Task The_plan_hash_changes_when_a_row_is_edited_here()
    {
        using var app = await ImportedAsync();
        app.X.Set("tx-bakery", nameof(YnabTransaction.Memo), "rye");
        var withUpdate = (await app.PreviewOk()).Str("planHash");
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{(await RowAsync(app, "tx-bakery"))!.Id}", new { amountCents = -3_000 }));
        var afterEdit = await app.PreviewOk();
        Assert.NotEqual(withUpdate, afterEdit.Str("planHash"));
        Assert.Single(afterEdit.Items("left-edited-here"));
    }

    [Fact]
    public async Task A_starting_balance_and_a_removed_category_plan_no_change_on_a_rerun()
    {
        using var app = await ImportedAsync();
        var again = await app.PreviewOk();
        Assert.Equal((0, 0), (again.Count("categories", "created"), again.Count("transactions", "updated")));
        var start = (await RowAsync(app, "tx-cash-start"))!;
        Assert.Equal((true, (Guid?)null, false), (start.IsStartingBalance, start.CategoryId, start.IsIncome));
    }
}
