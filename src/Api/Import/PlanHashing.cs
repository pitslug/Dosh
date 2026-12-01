using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Budgeting.Api.Import;

/// <summary>
/// The plan hash (SPEC 4.11): every write's kind, source id and field values in a fixed order, the budget id, the source's
/// plan id, the allocation option, the accounts listed as not adding up and the importer's version. Nothing that depends on today's date enters it, and no id
/// the app generates: something the plan creates is named by its source id (a new payee by its normalised name),
/// something that exists by its app id (a payee found through its names, SPEC 4.12).
/// </summary>
public static class PlanHashing
{
    public static string Compute(ImportPlan plan)
    {
        var c = new Canon();
        c.Add("importer", ImportPlanner.Version);
        c.Add("budget", plan.BudgetId.ToString("N"));
        c.Add("plan", plan.SourcePlanId);
        c.Add("replaceAllocations", plan.ReplaceAllocations);

        foreach (var a in plan.Accounts.OrderBy(a => a.SourceId, StringComparer.Ordinal))
        {
            string[] line =
            [
                "account", a.SourceId, a.Name, a.Group.ToString(), a.TrackingKind?.ToString() ?? "", a.CloseAfter ? "close" : "open",
                Num(a.ValuationCents), a.Reconciliation is { } r ? r.At.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) : "",
                Num(a.Reconciliation?.BalanceCents),
            ];
            // A chosen payment category is part of the account's line; with none the line is as it always was.
            c.Add(a.PaymentCategorySourceId is string chosen ? [.. line, "payment:" + chosen] : line);
        }
        foreach (var g in plan.Groups.OrderBy(g => g.SourceId, StringComparer.Ordinal))
            c.Add("group", g.SourceId, g.Name, Num(g.SortOrder));
        foreach (var k in plan.Categories.OrderBy(k => k.SourceId, StringComparer.Ordinal))
            c.Add("category", k.SourceId, k.Group.Key, k.Name, Num(k.SortOrder), k.Hidden ? "hidden" : "shown",
                k.Need is { } n ? $"{n.Kind}:{n.AmountCents}:{n.Mode}" : "");
        foreach (var create in plan.Creates.OrderBy(x => x.Row.Account.Key, StringComparer.Ordinal).ThenBy(x => x.Row.ImportId, StringComparer.Ordinal))
            c.Add("create", Row(create.Row));
        foreach (var u in plan.Updates.OrderBy(u => u.RowId))
            c.Add("update", u.RowId.ToString("N"), Row(u.Row), u.FormerOtherSide is { } f ? Row(f) : "", u.HashedReleaseOfFormerLeg ? "release" : "",
                Held(u.Held));
        foreach (var d in plan.Deletes.OrderBy(d => d.RowId))
            c.Add("delete", d.RowId.ToString("N"), d.ImportId, Held(d.Held));
        foreach (var a in plan.AllocationSets.OrderBy(a => a.Month).ThenBy(a => a.Category.Key, StringComparer.Ordinal))
            c.Add("allocation", Num(a.Month), a.Category.Key, Num(a.AmountCents));
        foreach (var r in plan.AllocationRemovals.OrderBy(r => r.AllocationId))
            c.Add("allocation-removal", r.AllocationId.ToString("N"), Num(r.Month), r.CategoryId.ToString("N"));
        // A preview that warned of one gap never applies under another: the source's figures for each listed account.
        foreach (var u in plan.Unbalanced.OrderBy(u => u.AccountId, StringComparer.Ordinal))
            c.Add("unbalanced", u.AccountId, Num(u.TransactionsCents), Num(u.SourceCents));
        return c.Hash();
    }

    private static string Num(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";

    private static string Held(IReadOnlyList<HeldRow> held) =>
        string.Join(",", held.OrderBy(h => h.Id).Select(h => $"{h.Id:N}@{h.Revision}"));

    private static string Row(PlannedRow r)
    {
        var c = new Canon();
        c.Add(r.SourceId, r.Account.Key, r.ImportId, r.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Num(r.AmountCents),
            r.Payee?.Key ?? "", r.Category?.Key ?? "", r.IsIncome ? "income" : "", r.Memo, r.State.ToString(), r.NeedsApproval ? "waiting" : "approved",
            r.IsStartingBalance ? "start" : "");
        foreach (var line in r.Splits ?? []) c.Add("line", line.Category?.Key ?? "", Num(line.AmountCents), line.Memo);
        if (r.Transfer is { } s) c.Add("transfer", s.Account.Key, s.ImportId, s.State.ToString(), s.NeedsApproval ? "waiting" : "approved", s.Memo);
        return c.Text;
    }

    /// <summary>Length-prefixed values, so no name or memo can make two different plans read the same.</summary>
    private sealed class Canon
    {
        private readonly StringBuilder _text = new();

        public string Text => _text.ToString();

        public void Add(string kind, bool value) => Add(kind, value ? "1" : "0");

        public void Add(params string[] values)
        {
            foreach (var v in values) _text.Append(v.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(v).Append('|');
            _text.Append('\n');
        }

        public string Hash() => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_text.ToString()))).ToLowerInvariant();
    }
}
