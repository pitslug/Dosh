using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Budgeting.Api.Undo;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using BudgetRow = Budgeting.Api.Budgets.Budget;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// Every field of every row of budget data as text that does not depend on generated ids or on the database: each id is
/// replaced by a label made from what the row is (an account by its external id, a transaction by its account and import id,
/// a split line by its parent and position, a transfer pair by its first leg, any other row by its own fields), values are
/// written the same way on sqlite and Postgres, and rows are sorted. Undo steps, the moves list's rows and category aliases are left out: hand
/// edits and merges write them, the import never does (it reads aliases only). So is the bank feed's own data (connections, links, connect attempts). Two states print the same exactly when they hold the same rows with the same fields and revisions.
/// </summary>
internal static partial class ImportStateText
{
    public static async Task<(string Text, Dictionary<Guid, string> Labels)> DumpAsync(AppDbContext db)
    {
        var types = db.Model.GetEntityTypes()
            .Where(e => typeof(IBudgetOwned).IsAssignableFrom(e.ClrType) && e.ClrType != typeof(UndoStep) && e.ClrType != typeof(Budgeting.Api.Budget.AllocationChange)
                && e.ClrType != typeof(Budgeting.Api.Categories.CategoryAlias)
                // An import never reads or writes a payee rule (docs/SPEC.md 4.12, "Payee rules").
                && e.ClrType != typeof(Budgeting.Api.Payees.PayeeRule)
                // Nor a loan simulator scenario (docs/SPEC.md 4.27).
                && e.ClrType != typeof(Budgeting.Api.LoanSimulator.LoanScenario)
                // Nor a bank file import's saved columns (docs/SPEC.md 4.31).
                && e.ClrType != typeof(Budgeting.Api.FileImport.FileImportColumns)
                // Nor a need snoozed for a month (docs/SPEC.md 4.47).
                && e.ClrType != typeof(Budgeting.Api.Categories.NeedSnooze)
                // Nor the AI assistant's marks (docs/SPEC.md 4.42): only its tools write one.
                && e.ClrType != typeof(Budgeting.Api.Assistant.AssistantMark)
                && e.ClrType.Namespace != typeof(Budgeting.Api.BankFeed.BankConnection).Namespace)
            .ToList();
        var rows = new Dictionary<Type, List<object>>();
        foreach (var type in types)
            rows[type.ClrType] = await (Task<List<object>>)LoadMethod.MakeGenericMethod(type.ClrType).Invoke(null, [db])!;

        var labels = new Dictionary<Guid, string> { [TestHost.DefaultBudgetId] = "budget" };
        void Label(Guid id, string label)
        {
            if (labels.ContainsValue(label)) throw new InvalidOperationException($"Two rows print as {label}; the state text needs a finer label.");
            labels.Add(id, label);
        }
        string L(Guid? id) => id is Guid g ? labels.TryGetValue(g, out var l) ? l : g.ToString() : "null";

        foreach (var a in rows[typeof(Account)].Cast<Account>()) Label(a.Id, "account:" + (a.ExternalId ?? a.Name));
        foreach (var g in rows[typeof(CategoryGroup)].Cast<CategoryGroup>()) Label(g.Id, "group:" + (g.ExternalId ?? g.Name));
        foreach (var c in rows[typeof(Category)].Cast<Category>()) Label(c.Id, "category:" + (c.ExternalId ?? c.Kind + " " + c.Name));
        foreach (var p in rows[typeof(Payee)].Cast<Payee>()) Label(p.Id, "payee:" + p.Name);
        var entityTypes = types.ToDictionary(t => t.ClrType);
        foreach (var s in rows[typeof(ScheduledItem)]) Label(Id(s), "scheduled:" + Fields(entityTypes[typeof(ScheduledItem)], s, L, withId: false));
        var transactions = rows[typeof(Transaction)].Cast<Transaction>().ToList();
        foreach (var t in transactions.Where(t => t.SplitParentId is null))
            Label(t.Id, "tx:" + L(t.AccountId) + "/" + (t.ImportId ?? $"no import id {t.Date:yyyy-MM-dd} {t.AmountCents} {Value(t.CreatedAt)}"));
        foreach (var line in transactions.Where(t => t.SplitParentId is not null))
            Label(line.Id, "line:" + L(line.SplitParentId) + "@" + Value(line.CreatedAt));
        // A transfer pair is named by its first leg.
        foreach (var pair in transactions.Where(t => t.TransferPairId is not null).GroupBy(t => t.TransferPairId!.Value))
            Label(pair.Key, "pair:" + pair.Select(t => L(t.Id)).Order(StringComparer.Ordinal).First());

        // The import hash covers generated ids (the payee, the category), so it is shown as whether it is the hash of the row's
        // stored fields and lines, which is all anything reads it for.
        var linesOf = transactions.Where(t => t.SplitParentId is not null).ToLookup(t => t.SplitParentId!.Value);
        foreach (var t in transactions.Where(t => t.ImportHash is not null))
            t.ImportHash = t.ImportHash == ImportHashing.Compute(t, linesOf[t.Id]) ? "hash of its stored fields" : "hash of other fields";

        var done = new HashSet<Type> { typeof(Account), typeof(CategoryGroup), typeof(Category), typeof(Payee), typeof(ScheduledItem), typeof(Transaction) };
        foreach (var type in types.Where(t => !done.Contains(t.ClrType)).OrderBy(t => t.ClrType.Name, StringComparer.Ordinal))
            foreach (var row in rows[type.ClrType].Select(r => (Row: r, Text: Fields(type, r, L, withId: false))).OrderBy(r => r.Text, StringComparer.Ordinal))
                Label(Id(row.Row), type.ClrType.Name + ":" + row.Text);

        var text = new StringBuilder();
        var budget = await db.Set<BudgetRow>().AsNoTracking().SingleAsync(b => b.Id == TestHost.DefaultBudgetId);
        text.Append("Budget import source: ").Append(budget.ImportSource ?? "null").Append(' ').Append(budget.ImportSourceId ?? "null").Append('\n');
        foreach (var type in types.OrderBy(t => t.ClrType.Name, StringComparer.Ordinal))
        {
            var lines = rows[type.ClrType].Select(r => Fields(type, r, L, withId: true)).Order(StringComparer.Ordinal).ToList();
            text.Append(type.ClrType.Name).Append(" (").Append(lines.Count).Append(")\n");
            foreach (var line in lines) text.Append("  ").Append(line).Append('\n');
        }
        return (text.ToString(), labels);
    }

    /// <summary>An import report as indented JSON, without the plan hash (it covers generated ids) and with ids labelled.</summary>
    public static string Report(JsonElement report, Dictionary<Guid, string> labels)
    {
        var node = JsonNode.Parse(report.GetRawText())!.AsObject();
        node.Remove("planHash");
        var json = node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).Replace("\r\n", "\n", StringComparison.Ordinal);
        return GuidText().Replace(json, m => labels.TryGetValue(Guid.Parse(m.Value), out var l) ? l : "unlabelled-id");
    }

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidText();

    private static readonly System.Reflection.MethodInfo LoadMethod =
        typeof(ImportStateText).GetMethod(nameof(LoadAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

    private static async Task<List<object>> LoadAsync<T>(AppDbContext db) where T : class =>
        (await db.Set<T>().AsNoTracking().ToListAsync()).Cast<object>().ToList();

    private static Guid Id(object row) => (Guid)row.GetType().GetProperty("Id")!.GetValue(row)!;

    private static string Fields(IEntityType type, object row, Func<Guid?, string> label, bool withId) =>
        string.Join(" | ", type.GetProperties()
            .Where(p => withId || p.Name != "Id")
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => p.Name + "=" + Value(p.GetGetter().GetClrValue(row), label)));

    private static string Value(object? value, Func<Guid?, string>? label = null) => value switch
    {
        null => "null",
        Guid g => label is null ? g.ToString() : label(g),
        DateTimeOffset d => d.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture),
        DateTime d => d.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        string s => "\"" + s.Replace("\n", "\\n", StringComparison.Ordinal) + "\"",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };
}
