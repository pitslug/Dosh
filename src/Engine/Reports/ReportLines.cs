using Budgeting.Engine.BudgetMaths;

namespace Budgeting.Engine.Reports;

/// <summary>
/// Which rows count as income and spending for the reports (spec 4.28, Profit and loss and Spending). Pure.
///
/// Every entry of the budget is classified first with the budget's own effect table (<see cref="EntryEffects.Classify"/>, lone
/// legs judged with <see cref="TransferPairs"/> over every entry, spec 2.4), so a row the engine refuses fails the report
/// whatever the range, and leaving an account out never changes how a transfer's other leg is judged. Only then are the entries
/// dated from the start to the end on the chosen accounts kept, and each gives at most one line, from the first matching row:
///
/// | The entry | Line |
/// |---|---|
/// | a starting balance, or a balancing row while it still has the effect the reconcile gave it (<see cref="IsUnchangedBalancingRow"/>) | none |
/// | the cash leg of a whole transfer with a loan, with the income effect | spending of minus its amount, under the loan's payment category (Uncategorised when the loan has none) |
/// | income effect | income of its amount, under its payee |
/// | cash activity on a category or on the Uncategorised bucket | spending of minus its amount, under that category |
/// | credit activity | spending of minus its amount, under its category |
/// | a card row with no category that is not a transfer leg, or is a lone one | spending of minus its amount, under Uncategorised |
/// | payment activity, and every other entry with no effect | none |
///
/// <c>IsBalancing</c> says where a row came from, not what it counts as: a balancing row a person has given a category (or, on
/// cash, taken the income flag off, or made one leg of a whole transfer) is judged by the rows below like any other row, as the
/// budget judges it.
///
/// A line's payee is the entry's payee; with none, a transfer leg (whole or lone: it still names its other account) is listed
/// under its other account and any other entry under no payee.
/// </summary>
public static class ReportLines
{
    /// <summary>
    /// The lines of the entries dated from <paramref name="from"/> to <paramref name="to"/> (both included) on the accounts in
    /// <paramref name="accountIds"/>, in the order of <see cref="ReportInputs.Entries"/>.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// Any entry of the budget is one the budget calculation refuses, <paramref name="from"/> is after <paramref name="to"/>, or
    /// an account id is not one of the budget's accounts.
    /// </exception>
    public static IReadOnlyList<ReportLine> Build(ReportInputs inputs, DateOnly from, DateOnly to, IEnumerable<Guid> accountIds)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(accountIds);
        if (from > to) throw new ArgumentException($"The start {from} is after the end {to}.", nameof(from));

        var entries = inputs.Entries.Select(e => e.Entry).ToList();
        var model = BudgetModel.Create(new BudgetInputs(inputs.Accounts, inputs.Categories, [], entries));
        var chosen = accountIds.ToHashSet();
        foreach (var id in chosen) model.Account(id);

        // Every entry is judged, lone or whole and its effect, before any filter.
        var lone = TransferPairs.LoneFlags(entries);
        var lines = new List<ReportLine>();
        for (var i = 0; i < entries.Count; i++)
        {
            var effect = EntryEffects.Classify(entries[i], model, lone[i]);
            var entry = entries[i];
            if (!chosen.Contains(entry.AccountId) || entry.Date < from || entry.Date > to) continue;
            if (LineFor(inputs.Entries[i], effect, lone[i], model, i) is { } line) lines.Add(line);
        }
        return lines;
    }

    private static ReportLine? LineFor(ReportEntry reportEntry, EntryEffect effect, bool isLone, BudgetModel model, int index)
    {
        var entry = reportEntry.Entry;

        // A starting balance, or a balancing row while it still has the effect the reconcile gave it | none
        if (entry.IsStartingBalance || IsUnchangedBalancingRow(reportEntry, isLone, model)) return null;

        var payee = reportEntry.PayeeId is Guid payeeId ? ReportPayee.Of(payeeId)
            : entry.TransferAccountId is Guid other ? ReportPayee.TransferWith(other)
            : ReportPayee.None;
        ReportLine Spending(Guid category) =>
            new(ReportLineKind.Spending, -entry.Amount, entry.Date, entry.AccountId, category, payee, index);

        // The cash leg of a whole transfer with a loan, with the income effect | spending under the loan's payment category
        if (effect.Kind == EffectKind.Income && !isLone
            && entry.TransferAccountId is Guid otherId && model.Account(otherId) is { Kind: AccountKind.Loan } loan)
            return Spending(loan.PaymentCategoryId ?? BudgetCalculator.UncategorisedId);

        switch (effect.Kind)
        {
            // Income effect | income under its payee
            case EffectKind.Income:
                return new ReportLine(ReportLineKind.Income, entry.Amount, entry.Date, entry.AccountId, null, payee, index);
            // Cash activity on a category or on the Uncategorised bucket | spending under that category
            case EffectKind.CashActivity:
            // Credit activity | spending under its category
            case EffectKind.CreditActivity:
                return Spending(effect.CategoryId);
        }

        // A card row with no category that is not a transfer leg, or is a lone one | spending under Uncategorised
        if (model.Account(entry.AccountId).Kind == AccountKind.CreditCard && entry.CategoryId is null
            && (entry.TransferAccountId is null || isLone))
            return Spending(BudgetCalculator.UncategorisedId);

        // Payment activity, and every other entry with no effect | none
        return null;
    }

    /// <summary>
    /// Whether a balancing row still has the effect the reconcile gave it (spec 4.4): a plain row (not one leg of a whole
    /// transfer; a lone leg is the plain row it is) with no category, carrying the income flag on a cash account and not elsewhere.
    /// A category, on any account, makes it count like any categorised row (a split line is its own entry and always has one);
    /// on cash, a balancing row with neither a category nor income is cash activity on the Uncategorised bucket in the budget,
    /// and so spending here.
    /// </summary>
    private static bool IsUnchangedBalancingRow(ReportEntry reportEntry, bool isLone, BudgetModel model)
    {
        var entry = reportEntry.Entry;
        return reportEntry.IsBalancing
            && entry.CategoryId is null
            && (entry.TransferAccountId is null || isLone)
            && entry.IsIncome == (model.Account(entry.AccountId).Kind == AccountKind.Cash);
    }
}
