using Budgeting.Api.Categories;
using Budgeting.Engine.Needs;

namespace Budgeting.Api.Budget;

/// <summary>
/// Getting started (owner, 19 December 2026; docs/SPEC.md 4.38): which of the six steps the budget has done, as at today
/// whatever month is viewed, what today's month still has to give a job, and whether the suggested list is offered. Every
/// budget gets it, whatever its age: the card goes by what is done. The client works none of it out.
/// </summary>
public sealed record GettingStartedView(
    bool Accounts, bool Pay, bool Envelopes, bool Needs, bool Allocated, bool Spending, long StillNeedsAJobCents, bool OffersSuggestedList);

/// <summary>
/// Works out <see cref="GettingStartedView"/> only from the rows the budget read already loaded and its own engine run: no
/// query of its own. Called only from <see cref="BudgetService.MonthAsync"/>, like <see cref="DaysOfCash"/>.
/// </summary>
public static class GettingStarted
{
    public static GettingStartedView For(BudgetSnapshot s, BudgetComputation c)
    {
        var unallocated = c.CurrentResult.Unallocated.Cents;
        var hidden = s.Categories.Where(x => x.IsHidden).Select(x => x.Id).ToHashSet();
        // A shown leaf of the person's own: a hidden parent hides its line items with it.
        var envelopes = s.Categories.Where(x => x.Kind == CategoryKind.Normal && !x.IsHidden && s.IsLeaf(x.Id)
            && (x.ParentId is not Guid parent || !hidden.Contains(parent))).Select(x => x.Id).ToHashSet();
        return new GettingStartedView(
            Accounts: s.Accounts.Any(a => !a.IsClosed),
            Pay: s.ActivePays.Any(),
            Envelopes: envelopes.Count > 0,
            // A need in effect on one of those: never a loan's repayment or the monthly buffer's, which the app makes itself.
            Needs: s.Needs.Any(n => n.Value is not BufferNeed && envelopes.Contains(n.Key)),
            // Any money allocated, in any month (owner, 19 December 2026): never Unallocated at zero, which every pay undoes.
            Allocated: s.Allocations.Any(a => a.AmountCents != 0),
            Spending: s.Transactions.Any(t => !t.IsStartingBalance && !t.IsBalancing),
            StillNeedsAJobCents: Math.Max(0, unallocated),
            OffersSuggestedList: StarterCategories.Offered(s.Categories));
    }
}
