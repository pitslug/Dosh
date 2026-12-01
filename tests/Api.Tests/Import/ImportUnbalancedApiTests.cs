using System.Net;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// Through the API with the stub: an account whose transactions do not add up to the source's balance previews with a
/// warning, applies, and lands with the balance its transactions give. Every name and figure is invented.
/// </summary>
public class ImportUnbalancedApiTests
{
    private static async Task<Guid> AccountAsync(ImportApp app, string externalId)
    {
        var id = Guid.Empty;
        await app.WithDbAsync(async db => id = (await db.Set<Account>().SingleAsync(a => a.ExternalId == externalId)).Id);
        return id;
    }

    private static List<JsonElement> Unbalanced(JsonElement report) => report.GetProperty("unbalanced").EnumerateArray().ToList();

    /// <summary>The budget as the importer reads it, for a planner test of a re-run against real rows.</summary>
    private static async Task<ImportSnapshot> SnapshotAsync(ImportApp app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(app.Budget);
        return await scope.ServiceProvider.GetRequiredService<ImportSnapshotLoader>().LoadAsync(default);
    }

    private static readonly string[] LostRows = ["tx-pay", "tx-bakery", "tx-removed-category"];

    /// <summary>The household imported, then an export that has lost three of the everyday account's rows (fewer than half)
    /// while the source's balance for it is unchanged: that account no longer adds up in the export.</summary>
    private static async Task<ImportApp> HouseholdThenRowsLostAsync()
    {
        var app = new ImportApp { X = ExportBuilder.Household() };
        await app.ImportOk();
        var balance = app.X.Build().Accounts!.Single(a => a.Id == "acct-everyday").Balance!.Value / 10;
        app.X.Transactions.RemoveAll(t => LostRows.Contains(t.Id));
        app.X.Balance("acct-everyday", balance);
        return app;
    }

    [Fact]
    public async Task The_planner_never_deletes_a_row_on_the_strength_of_an_export_in_which_its_account_does_not_add_up()
    {
        using var app = await HouseholdThenRowsLostAsync();

        var plan = ImportPlanner.Plan(app.X.Build(), await SnapshotAsync(app), new ImportOptions(false));

        Assert.Empty(plan.Deletes);
        Assert.Equal(LostRows.Order(StringComparer.Ordinal), plan.Items.Where(i => i.Code == "gone-account-does-not-add-up").Select(i => i.SourceId!).Order(StringComparer.Ordinal));
        Assert.Equal(
            "The transaction of $3,000.00 on 2026-11-01 in Everyday is no longer in YNAB. It was kept because Everyday's transactions in YNAB do not add up to its balance there.",
            plan.Items.Single(i => i.SourceId == "tx-pay").Text);
        Assert.True(plan.RowsLeftAlone >= 3);
        // The rows kept, its balance here is YNAB's: nothing to warn of.
        Assert.Empty(plan.Unbalanced);
    }

    [Fact]
    public async Task A_rerun_against_an_export_that_lost_rows_keeps_them_and_the_balance_and_a_rerun_after_that_plans_no_writes()
    {
        using var app = await HouseholdThenRowsLostAsync();
        var everyday = await AccountAsync(app, "acct-everyday");
        var before = (await app.Api.Account(everyday)).Cents("balanceCents");

        var preview = await app.PreviewOk();
        Assert.Equal(0, preview.Count("transactions", "deleted"));
        Assert.Equal(3, preview.Items("gone-account-does-not-add-up").Count());
        await app.Api.Ok(app.Apply(preview.Str("planHash")!));

        Assert.Equal(before, (await app.Api.Account(everyday)).Cents("balanceCents"));
        Assert.Equal(9, (await app.Api.Transactions(everyday)).GetArrayLength());
        var again = await app.PreviewOk();
        foreach (var kind in new[] { "accounts", "categoryGroups", "categories", "transactions", "allocations" })
            foreach (var what in new[] { "created", "updated", "deleted" })
                Assert.True(again.Count(kind, what) == 0, $"{kind} {what}");
    }

    [Fact]
    public async Task For_an_account_already_here_the_warning_gives_its_balance_as_it_stands_not_after_the_plans_own_changes()
    {
        using var app = new ImportApp();
        var (x, _, loan) = ImportUnbalancedTests.LoanWithGap();
        app.X = x;
        await app.ImportOk();
        x.Tx(loan, 10_000, "2026-11-19", payee: "Extra repayment");

        var line = Assert.Single(Unbalanced(await app.PreviewOk()));

        Assert.Equal(-1_940_000L, line.Cents("hereCents"));
        Assert.Contains("Its balance here is -$19,400.00, worked out from its transactions.", line.Str("text"));
    }

    [Fact]
    public async Task A_tracking_account_that_does_not_add_up_is_listed_on_the_run_that_creates_it_and_not_on_a_rerun()
    {
        using var app = new ImportApp();
        var x = ExportBuilder.Household();
        x.Balance("acct-house", 62_000_000);
        app.X = x;

        var first = await app.ImportOk();
        Assert.Equal(["acct-house"], Unbalanced(first).Select(u => u.Str("accountId")));

        Assert.Empty(Unbalanced(await app.PreviewOk()));
    }

    [Fact]
    public async Task The_applied_report_words_the_warning_in_the_past_tense()
    {
        using var app = new ImportApp();
        (app.X, _, _) = ImportUnbalancedTests.LoanWithGap();

        var applied = await app.ImportOk();

        Assert.Equal(
            "Home Loan's transactions add up to -$19,400.00, but YNAB shows -$19,495.00: $95.00 apart. It was brought across as its "
            + "transactions stand, so its balance here is -$19,400.00. Reconcile it to correct the difference.",
            Assert.Single(Unbalanced(applied)).Str("text"));
        Assert.False(Assert.Single(Unbalanced(applied)).TryGetProperty("appliedText", out _));
    }

    [Fact]
    public async Task A_loan_that_does_not_add_up_previews_with_the_warning_and_applies_with_the_balance_its_transactions_give()
    {
        using var app = new ImportApp();
        var (x, _, loan) = ImportUnbalancedTests.LoanWithGap();
        app.X = x;

        var preview = await app.PreviewOk();
        var line = Assert.Single(Unbalanced(preview));
        Assert.Equal((loan, "Home Loan", -1_940_000L, -1_949_500L, -9_500L), (line.Str("accountId"), line.Str("account"),
            line.Cents("transactionsCents"), line.Cents("sourceCents"), line.Cents("differenceCents")));
        Assert.StartsWith("Home Loan's transactions add up to -$19,400.00, but YNAB shows -$19,495.00", line.Str("text"));

        var applied = await app.Api.Ok(app.Apply(preview.Str("planHash")!));

        Assert.Single(Unbalanced(applied));
        var id = await AccountAsync(app, loan);
        var account = await app.Api.Account(id);
        Assert.Equal(-1_940_000L, account.Cents("balanceCents"));
        Assert.False(account.GetProperty("isClosed").GetBoolean());
        // No row was invented to close the gap: the loan holds exactly the source's two rows.
        Assert.Equal(2, (await app.Api.Transactions(id)).GetArrayLength());
    }

    [Fact]
    public async Task Closed_accounts_that_do_not_add_up_are_brought_across_and_closed_only_when_their_transactions_add_up_to_zero()
    {
        using var app = new ImportApp();
        var x = ExportBuilder.Household();
        var withMoney = x.Account("Old Loan", "personalLoan", closed: true, id: "acct-old-loan");
        x.Tx(withMoney, -1_240, "2026-02-01", payee: ExportBuilder.StartingBalancePayeeName);
        x.Balance(withMoney, 0);
        var paidOff = x.Account("Bike Loan", "personalLoan", closed: true, id: "acct-bike-loan");
        x.Tx(paidOff, -80_000, "2026-01-01", payee: ExportBuilder.StartingBalancePayeeName);
        x.Transfer(paidOff, "acct-everyday", 80_000, "2026-06-01", toCategoryId: "cat-fun");
        x.Balance(paidOff, -700);
        app.X = x;

        var report = await app.ImportOk();

        Assert.Equal(["acct-bike-loan", "acct-old-loan"], Unbalanced(report).Select(u => u.Str("accountId")));
        Assert.Contains(report.Items("account-left-open"), i => i.Str("sourceId") == withMoney);
        var open = await app.Api.Account(await AccountAsync(app, withMoney));
        Assert.Equal((false, -1_240L), (open.GetProperty("isClosed").GetBoolean(), open.Cents("balanceCents")));
        var closed = await app.Api.Account(await AccountAsync(app, paidOff));
        Assert.Equal((true, 0L), (closed.GetProperty("isClosed").GetBoolean(), closed.Cents("balanceCents")));

        // On a re-run the one closed here at zero is not told to reconcile (which a closed account refuses); the open one still is.
        Assert.Equal([withMoney], Unbalanced(await app.PreviewOk()).Select(u => u.Str("accountId")));
    }

    [Fact]
    public async Task A_gap_that_changes_in_the_source_between_preview_and_apply_is_plan_changed_and_applies_nothing()
    {
        using var app = new ImportApp();
        var (x, _, loan) = ImportUnbalancedTests.LoanWithGap();
        app.X = x;
        var preview = await app.PreviewOk();
        x.Balance(loan, -1_949_600);
        var before = await app.DumpAsync();

        var response = await app.Apply(preview.Str("planHash")!);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("plan-changed", body.Str("code"));
        Assert.Equal(-9_600L, Assert.Single(Unbalanced(body.GetProperty("report"))).Cents("differenceCents"));
        Assert.Equal(before, await app.DumpAsync());
    }

    [Fact]
    public async Task An_unchanged_rerun_with_a_standing_gap_plans_no_writes_lists_nothing_new_and_still_warns_until_reconciled_here()
    {
        using var app = new ImportApp();
        var (x, _, loan) = ImportUnbalancedTests.LoanWithGap();
        app.X = x;
        await app.ImportOk();

        var rerun = await app.PreviewOk();

        Assert.Empty(rerun.Items());
        foreach (var kind in new[] { "accounts", "categoryGroups", "categories", "transactions", "allocations" })
            foreach (var what in new[] { "created", "updated", "deleted" })
                Assert.True(rerun.Count(kind, what) == 0, $"{kind} {what}");
        var line = Assert.Single(Unbalanced(rerun));
        Assert.Equal(
            "Home Loan's transactions add up to -$19,400.00, but YNAB shows -$19,495.00: $95.00 apart. Its balance here is -$19,400.00, "
            + "worked out from its transactions. Reconcile it to correct the difference.",
            line.Str("text"));
        await app.Api.Ok(app.Apply(rerun.Str("planHash")!));

        // Reconciled here to the source's figure with a balancing row: the gap no longer matters here, so nothing warns.
        var id = await AccountAsync(app, loan);
        var cleared = (await app.Api.Account(id)).Cents("clearedBalanceCents");
        await app.Api.Ok(app.Api.Post($"/api/accounts/{id}/reconcile", new { bankBalanceCents = cleared - 9_500, addBalancingTransaction = true }));

        var after = await app.PreviewOk();
        Assert.Empty(Unbalanced(after));
        Assert.Equal(0, after.Count("transactions", "created") + after.Count("transactions", "updated") + after.Count("transactions", "deleted"));
    }

    [Fact]
    public async Task The_previewed_and_applied_events_carry_the_count_of_accounts_that_do_not_add_up_and_no_name_or_amount()
    {
        using var app = new ImportApp();
        var (x, cash, loan) = ImportUnbalancedTests.LoanWithGap();
        x.Balance(cash, 440_123);
        app.X = x;

        var preview = await app.PreviewOk();
        await app.Api.Ok(app.Apply(preview.Str("planHash")!));

        var previewed = Assert.Single(app.Records.Where("Import previewed"));
        var applied = Assert.Single(app.Records.Where("Import applied"));
        Assert.Equal((2, 2), (previewed["Unbalanced"], applied["Unbalanced"]));
        foreach (var text in new[] { app.Records.Everything, app.Logs.All })
            foreach (var secret in new[] { "Home Loan", "Everyday", "19,495", "19,400", "95.00", "4,401.23", loan, cash })
                Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
    }
}
