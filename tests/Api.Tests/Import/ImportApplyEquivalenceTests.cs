using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Import.Ynab;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// An import's apply writes exactly what it wrote before change detection inside the import became manual (SPEC 4.11,
/// "Cost"). The expected text in <c>Expected/import-apply-equivalence.txt</c> was recorded by running this test on the
/// code before that change (commit "Import apply equivalence: expectation recorded on the unchanged apply"), with
/// IMPORT_EQUIVALENCE_RECORD=1; it holds every
/// stored row's fields and revision, every report, and its counts, for a first import of a few hundred invented rows and
/// a re-run with changes on both sides. Record again only for a change that is meant to change what an import writes.
/// One such change was made by hand (1 December 2026): the payment category of the card the import closes is hidden
/// (<c>IsHidden=true</c> on "Card C", once per stage), and nothing else differs. Recorded again on 8 December 2026 for the new
/// stored column <c>Payee.IsProvisional</c>: every payee gains <c>IsProvisional=false</c>, and stripping it gives back the old
/// file exactly.
/// </summary>
public class ImportApplyEquivalenceTests
{
    private const string RecordVariable = "IMPORT_EQUIVALENCE_RECORD";

    private static string ExpectedPath([CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "Expected", "import-apply-equivalence.txt");

    [Fact]
    public async Task A_first_import_and_a_rerun_with_changes_on_both_sides_write_exactly_what_they_wrote_before()
    {
        using var app = new ImportApp();
        var x = ImportScaleKit.Household(400);
        app.X = x;
        // This year's rows on Everyday (and the other legs of its transfers) are cleared, not reconciled, so both sides may change them.
        foreach (var t in x.Transactions.Where(t => (t.AccountId == "acct-everyday" || t.TransferAccountId == "acct-everyday") && t.Cleared == "reconciled"
                     && string.CompareOrdinal(t.Date, "2026-01-01") >= 0).ToList())
            x.Set(t.Id!, nameof(YnabTransaction.Cleared), "cleared");
        var text = new StringBuilder();

        var first = await app.ImportOk();
        await AppendAsync(app, text, "first import", first);

        // Here: three imported rows deleted (tombstones), two edited, one account reconciled.
        var plain = x.Transactions
            .Where(t => t.AccountId == "acct-everyday" && t.TransferAccountId is null && t.Cleared == "cleared"
                && !x.Subtransactions.Any(s => s.TransactionId == t.Id))
            .Select(t => t.Id!).ToList();
        Assert.True(plain.Count >= 16, $"The invented export has only {plain.Count} plain cleared rows on Everyday.");
        foreach (var id in plain.Take(3)) await app.Api.Ok(app.Api.Delete($"/api/transactions/{await RowIdAsync(app, id)}"));
        foreach (var id in plain.Skip(3).Take(2))
            await app.Api.Ok(app.Api.Patch($"/api/transactions/{await RowIdAsync(app, id)}", new { memo = "edited here" }));
        var savings = x.Accounts.Single(a => a.Name == "Savings A").Id!;
        var savingsId = await AccountIdAsync(app, savings);
        var cleared = (await app.Api.Account(savingsId)).Cents("clearedBalanceCents");
        await app.Api.Ok(app.Api.Post($"/api/accounts/{savingsId}/reconcile", new { bankBalanceCents = cleared }));

        // The source: the rows deleted and edited here change too; edits, approvals, removals, new rows, allocations.
        foreach (var id in plain.Take(5)) x.Set(id, nameof(YnabTransaction.Memo), "changed in the source");
        foreach (var id in plain.Skip(5).Take(4)) x.Set(id, nameof(YnabTransaction.Memo), "source memo");
        foreach (var id in plain.Skip(9).Take(3))
            x.Set(id, nameof(YnabTransaction.Amount), x.Transactions.Single(t => t.Id == id).Amount - 1_230);
        x.Transactions.RemoveAll(t => plain.Skip(12).Take(4).Contains(t.Id));
        var onSavings = x.Transactions.FirstOrDefault(t => t.AccountId == savings && t.TransferAccountId is null && t.Cleared == "cleared");
        if (onSavings is not null) x.Set(onSavings.Id!, nameof(YnabTransaction.Memo), "changed after the reconcile here");
        foreach (var t in x.Transactions.Where(t => t.Approved == false && t.TransferAccountId is null).Take(3).ToList())
        {
            x.Set(t.Id!, nameof(YnabTransaction.Approved), true);
            x.Set(t.Id!, nameof(YnabTransaction.Cleared), "cleared");
        }
        var transfer = x.Transactions.First(t => t.AccountId == "acct-everyday" && t.TransferAccountId is not null && t.Cleared != "reconciled"
            && x.Accounts.Single(a => a.Id == t.TransferAccountId) is { Type: "checking" or "savings", Closed: not true, OnBudget: true }
            && t.TransferAccountId != savings);
        x.Set(transfer.Id!, nameof(YnabTransaction.Amount), transfer.Amount - 5_000);
        x.Set(transfer.TransferTransactionId!, nameof(YnabTransaction.Amount), -(transfer.Amount));
        var gonePair = x.Transactions.Last(t => t.AccountId == "acct-everyday" && t.TransferAccountId is not null && t.Cleared != "reconciled"
            && t.Id != transfer.Id && x.Accounts.Single(a => a.Id == t.TransferAccountId).Type == "creditCard");
        x.Transactions.RemoveAll(t => t.Id == gonePair.Id || t.Id == gonePair.TransferTransactionId);
        var split = x.Subtransactions.Select(s => s.TransactionId).Distinct()
            .Select(id => x.Transactions.Single(t => t.Id == id)).First(t => t.Cleared != "reconciled" && t.AccountId != savings);
        var lines = x.Subtransactions.Where(s => s.TransactionId == split.Id).ToList();
        SetInit(lines[0], nameof(YnabSubtransaction.Amount), lines[0].Amount - 7_000);
        SetInit(lines[1], nameof(YnabSubtransaction.Amount), lines[1].Amount + 7_000);
        for (var i = 1; i <= 6; i++)
            x.Tx("acct-everyday", -(1_000 * i + 37), $"2026-11-{10 + i:D2}", payee: i % 2 == 0 ? "Invented Payee 001" : $"New Invented Payee {i}",
                categoryId: $"cat-g1-c{i}", cleared: i % 3 == 0 ? "uncleared" : "cleared", approved: i % 3 != 0, id: $"tx-new-{i}");
        x.Transfer("acct-everyday", x.Accounts.Single(a => a.Name == "Holiday").Id!, -12_345, "2026-11-17");
        x.Split("acct-everyday", -5_000, "2026-11-18", "New Invented Payee 9", ("cat-g2-c1", -3_000, null), ("cat-g2-c2", -2_000, null));
        var november = x.Months.Single(m => m.Month == "2026-11-01");
        foreach (var c in november.Categories!.Take(5)) SetInit(c, nameof(YnabCategory.Budgeted), c.Budgeted + 100_000);
        x.Months.RemoveAll(m => m.Month == "2021-12-01");

        var rerun = await app.ImportOk(replaceAllocations: true);
        await AppendAsync(app, text, "re-run with changes here and in the source, replacing allocations", rerun);

        var unchanged = await app.ImportOk();
        await AppendAsync(app, text, "unchanged re-run", unchanged);

        var actual = text.ToString();
        if (Environment.GetEnvironmentVariable(RecordVariable) == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ExpectedPath())!);
            await File.WriteAllTextAsync(ExpectedPath(), actual);
            return;
        }
        Assert.True(File.Exists(ExpectedPath()), $"No expected state at {ExpectedPath()}; record it on the code before the change with {RecordVariable}=1.");
        var expected = (await File.ReadAllTextAsync(ExpectedPath())).Replace("\r\n", "\n", StringComparison.Ordinal);
        AssertSameText(expected, actual);
    }

    /// <summary>Changes an init-only field of the invented export, as an edit in the source would.</summary>
    private static void SetInit(object target, string property, object? value) => target.GetType().GetProperty(property)!.SetValue(target, value);

    private static async Task AppendAsync(ImportApp app, StringBuilder text, string stage, JsonElement report)
    {
        var state = (Text: "", Labels: new Dictionary<Guid, string>());
        await app.WithDbAsync(async db => state = await ImportStateText.DumpAsync(db));
        text.Append("==== ").Append(stage).Append(": report\n").Append(ImportStateText.Report(report, state.Labels)).Append('\n');
        text.Append("==== ").Append(stage).Append(": state\n").Append(state.Text);
    }

    private static void AssertSameText(string expected, string actual)
    {
        var e = expected.Split('\n');
        var a = actual.Split('\n');
        var differences = new List<string>();
        for (var i = 0; i < Math.Max(e.Length, a.Length) && differences.Count < 10; i++)
        {
            var el = i < e.Length ? e[i] : "<end>";
            var al = i < a.Length ? a[i] : "<end>";
            if (el != al) differences.Add($"line {i + 1}\n  expected: {el}\n  actual:   {al}");
        }
        Assert.True(differences.Count == 0, "The import wrote something else than before:\n" + string.Join("\n", differences));
    }

    private static async Task<Guid> RowIdAsync(ImportApp app, string sourceId)
    {
        var id = Guid.Empty;
        await app.WithDbAsync(async db => id = (await db.Set<Transaction>().SingleAsync(t => t.ImportId == "ynab:" + sourceId)).Id);
        return id;
    }

    private static async Task<Guid> AccountIdAsync(ImportApp app, string externalId)
    {
        var id = Guid.Empty;
        await app.WithDbAsync(async db => id = (await db.Set<Account>().SingleAsync(a => a.ExternalId == externalId)).Id);
        return id;
    }
}
