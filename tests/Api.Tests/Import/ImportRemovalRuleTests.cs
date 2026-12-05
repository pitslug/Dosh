using System.Text.Json;
using System.Text.RegularExpressions;
using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Import;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// One rule decides whether an export justifies removing or unlinking a row here (SPEC 4.11, "Accounts that do not add up"):
/// every path that does so goes through <c>MayRemove</c>, which refuses when the row's account or its transfer's other
/// account does not add up in the export. Every name and figure is invented.
/// </summary>
public class ImportRemovalRuleTests
{
    private static async Task<ImportSnapshot> SnapshotAsync(ImportApp app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(app.Budget);
        return await scope.ServiceProvider.GetRequiredService<ImportSnapshotLoader>().LoadAsync(default);
    }

    private static async Task<Guid> AccountAsync(ImportApp app, string externalId)
    {
        var id = Guid.Empty;
        await app.WithDbAsync(async db => id = (await db.Set<Account>().SingleAsync(a => a.ExternalId == externalId)).Id);
        return id;
    }

    /// <summary>The household imported, then an export that has lost only the card's leg of the cash-to-card transfer while
    /// the card's balance in the source is unchanged: the card does not add up in that export.</summary>
    private static async Task<(ImportApp App, string CashLeg)> HouseholdThenCardLegLostAsync()
    {
        var app = new ImportApp { X = ExportBuilder.Household() };
        await app.ImportOk();
        var card = app.X.Build().Accounts!.Single(a => a.Id == "acct-visa").Balance!.Value / 10;
        var cardLeg = app.X.Transactions.Single(t => t.AccountId == "acct-visa" && t.TransferAccountId == "acct-everyday");
        var cashLeg = app.X.Transactions.Single(t => t.Id == cardLeg.TransferTransactionId).Id!;
        app.X.Transactions.Remove(cardLeg);
        app.X.Balance("acct-visa", card);
        return (app, cashLeg);
    }

    [Fact]
    public async Task A_lost_transfer_leg_on_an_account_that_does_not_add_up_is_not_unlinked_and_the_transfer_is_left_alone_whole()
    {
        var (app, cashLeg) = await HouseholdThenCardLegLostAsync();
        using var _ = app;

        var plan = ImportPlanner.Plan(app.X.Build(), await SnapshotAsync(app), new ImportOptions(false));

        Assert.Empty(plan.Deletes);
        Assert.DoesNotContain(plan.Updates, u => u.HashedReleaseOfFormerLeg);
        Assert.Empty(plan.Updates);
        var item = plan.Items.Single(i => i.Code == "left-account-does-not-add-up");
        Assert.Equal(cashLeg, item.SourceId);
        Assert.Equal(
            "The transaction of -$10.00 on 2026-11-11 in Everyday was left as it is: it is a transfer, and Visa's transactions in YNAB "
            + "do not add up to its balance there. YNAB differs in: transfer.",
            item.Text);
        Assert.Empty(plan.Unbalanced);
    }

    [Fact]
    public async Task Through_the_api_the_lost_leg_leaves_both_balances_and_the_transfer_as_they_were()
    {
        var (app, cashLeg) = await HouseholdThenCardLegLostAsync();
        using var _ = app;
        var visa = await AccountAsync(app, "acct-visa");
        var everyday = await AccountAsync(app, "acct-everyday");
        var before = ((await app.Api.Account(visa)).Cents("balanceCents"), (await app.Api.Account(everyday)).Cents("balanceCents"));

        var preview = await app.PreviewOk();
        Assert.Equal((0, 0), (preview.Count("transactions", "updated"), preview.Count("transactions", "deleted")));
        Assert.Single(preview.Items("left-account-does-not-add-up"));
        await app.Api.Ok(app.Apply(preview.Str("planHash")!));

        Assert.Equal(before, ((await app.Api.Account(visa)).Cents("balanceCents"), (await app.Api.Account(everyday)).Cents("balanceCents")));
        Transaction? row = null;
        await app.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.ImportId == "ynab:" + cashLeg));
        Assert.Equal(visa, row!.TransferAccountId);
    }

    // ---------------------------------------------------------------- the rule is the only way to a removal

    private static string PlannerSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.True(dir is not null, "Could not find the repository root from " + AppContext.BaseDirectory);
        return File.ReadAllText(Path.Combine(dir!.FullName, "src", "Api", "Import", "ImportPlanner.cs"));
    }

    /// <summary>The body of the method whose declaration contains <paramref name="declaration"/>, by brace matching.</summary>
    private static (int Start, int End) Body(string source, string declaration)
    {
        var at = source.IndexOf(declaration, StringComparison.Ordinal);
        Assert.True(at >= 0, "Not found: " + declaration);
        var open = source.IndexOf('{', at);
        var depth = 0;
        for (var i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return (open, i);
        }
        throw new InvalidOperationException("Unbalanced braces after " + declaration);
    }

    [Fact]
    public void Every_removal_or_unlink_the_planner_plans_goes_through_the_one_rule()
    {
        var source = PlannerSource();
        var delete = Body(source, " PlanDelete(Transaction ");
        var unlink = Body(source, " PlanUnlink(Transaction ");

        // Each gate asks the rule before it adds anything.
        foreach (var (start, end) in new[] { delete, unlink })
        {
            var body = source[start..end];
            var rule = body.IndexOf("MayRemove(", StringComparison.Ordinal);
            Assert.True(rule >= 0, "A removal gate does not ask MayRemove.");
            Assert.True(body.IndexOf("_plan.", StringComparison.Ordinal) is var add && (add < 0 || add > rule), "A gate writes to the plan before asking MayRemove.");
        }

        // A delete is planned in one place only, inside its gate.
        var deletes = Regex.Matches(source, @"\.Deletes\.Add\(").Select(m => m.Index).ToList();
        Assert.Single(deletes);
        Assert.InRange(deletes[0], delete.Start, delete.End);

        // An update that releases a former other leg (the leg removed or rewritten as plain) is planned only inside its gate.
        var releases = Regex.Matches(source, @"\bUpdate\([^;]*,\s*true\s*,").Select(m => m.Index).ToList();
        Assert.NotEmpty(releases);
        Assert.All(releases, at => Assert.InRange(at, unlink.Start, unlink.End));
        Assert.Single(Regex.Matches(source, @"new RowUpdate\("));
    }

    // ---------------------------------------------------------------- the balance after the plan, for an account already here

    private static List<JsonElement> Unbalanced(JsonElement report) => report.GetProperty("unbalanced").EnumerateArray().ToList();

    [Fact]
    public async Task For_an_account_already_here_the_preview_gives_its_balance_now_and_after_and_the_applied_report_matches_the_real_balance()
    {
        using var app = new ImportApp();
        var (x, _, loan) = ImportUnbalancedTests.LoanWithGap();
        app.X = x;
        await app.ImportOk();
        x.Tx(loan, 10_000, "2026-11-19", payee: "Extra repayment");

        var preview = Assert.Single(Unbalanced(await app.PreviewOk()));
        Assert.Contains("Its balance here is -$19,400.00 and will be -$19,300.00, worked out from its transactions.", preview.Str("text"));
        var applied = Assert.Single(Unbalanced(await app.ImportOk()));

        var real = (await app.Api.Account(await AccountAsync(app, loan))).Cents("balanceCents");
        Assert.Equal(-1_930_000L, real);
        Assert.Equal(real, applied.Cents("hereCents"));
        Assert.Equal(
            "Home Loan's transactions add up to -$19,300.00, but YNAB shows -$19,495.00: $195.00 apart. Its balance here is -$19,300.00, "
            + "worked out from its transactions. Reconcile it to correct the difference. YNAB adds a loan's interest to its balance without listing it as a transaction, so on a loan the gap is usually that interest.",
            applied.Str("text"));
    }

    [Fact]
    public async Task An_account_at_the_source_figure_that_the_run_itself_takes_off_it_is_listed_in_the_preview()
    {
        using var app = new ImportApp { X = ExportBuilder.Household() };
        await app.ImportOk();
        var everyday = app.X.Build().Accounts!.Single(a => a.Id == "acct-everyday").Balance!.Value / 10;
        app.X.Tx("acct-everyday", -2_500, "2026-11-18", payee: "Corner Shop", categoryId: "cat-fun");
        app.X.Balance("acct-everyday", everyday);

        var line = Assert.Single(Unbalanced(await app.PreviewOk()));

        Assert.Equal(("acct-everyday", everyday - 2_500), (line.Str("accountId"), line.Cents("hereCents")));
        Assert.Contains($"Its balance here is {CentsText.Format(everyday)} and will be {CentsText.Format(everyday - 2_500)},", line.Str("text"));
    }
}
