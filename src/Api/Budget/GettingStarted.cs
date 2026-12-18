using Budgeting.Api.Categories;
using Budgeting.Engine;

namespace Budgeting.Api.Budget;

/// <summary>
/// Getting started (owner, 19 December 2026; docs/SPEC.md 4.38): which of the five steps the budget has done, as at today
/// whatever month is viewed, what today's month still has to give a job, and whether the suggested list is offered. The
/// client works none of it out.
/// </summary>
public sealed record GettingStartedView(
    bool Accounts, bool Pay, bool Envelopes, bool EveryDollarHasAJob, bool Spending, long StillNeedsAJobCents, bool OffersSuggestedList);

/// <summary>
/// Works out <see cref="GettingStartedView"/> only from the rows the budget read already loaded and its own engine run: no
/// query of its own. Called only from <see cref="BudgetService.MonthAsync"/>, like <see cref="DaysOfCash"/>.
/// </summary>
public static class GettingStarted
{
    /// <summary>The cut-over (owner, 19 December 2026): only a budget created at or after it is new.</summary>
    public static readonly DateTimeOffset ShownFromDate = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Whether the budget is new for the card, from its own row: created at or after <see cref="ShownFromDate"/> and not brought
    /// by an import (a YNAB import brings a budget already in use). The third part, that the person sees no earlier budget, is
    /// <c>BudgetVisibility.SeesEarlierAsync</c>, asked only when this holds.
    /// </summary>
    public static bool IsNew(BudgetSnapshot s) => s.BudgetCreatedAt >= ShownFromDate && !s.BudgetImported;

    public static GettingStartedView For(BudgetSnapshot s, BudgetComputation c)
    {
        var unallocated = c.CurrentResult.Unallocated.Cents;
        // Money given a job this month or later: a later month's allocation is drawn from today's Unallocated.
        var allocated = s.Allocations.Any(a => a.AmountCents != 0 && YearMonth.FromKey(a.Month) >= s.CurrentMonth);
        var hidden = s.Categories.Where(x => x.IsHidden).Select(x => x.Id).ToHashSet();
        return new GettingStartedView(
            Accounts: s.Accounts.Any(a => !a.IsClosed),
            Pay: s.ActivePays.Any(),
            // A shown leaf of the person's own: a hidden parent hides its line items with it.
            Envelopes: s.Categories.Any(x => x.Kind == CategoryKind.Normal && !x.IsHidden && s.IsLeaf(x.Id)
                && (x.ParentId is not Guid parent || !hidden.Contains(parent))),
            EveryDollarHasAJob: allocated && unallocated <= 0,
            Spending: s.Transactions.Any(t => !t.IsStartingBalance && !t.IsBalancing),
            StillNeedsAJobCents: Math.Max(0, unallocated),
            OffersSuggestedList: StarterCategories.Offered(s.Categories));
    }
}
