using System.Text.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Budgets;

/// <summary>What someone may do with a budget they may see (docs/SPEC.md 4.39). No access at all is no value.</summary>
public enum BudgetAccessLevel
{
    View,
    Edit,
}

public static class BudgetAccessLevels
{
    public static BudgetAccessLevel Of(bool canEdit) => canEdit ? BudgetAccessLevel.Edit : BudgetAccessLevel.View;

    /// <summary>The word the API and the log use.</summary>
    public static string Word(bool canEdit) => canEdit ? "edit" : "view";
}

/// <summary>One budget a person or an invite has been given, and the access to it, as the API writes it.</summary>
public sealed record BudgetGrant(Guid BudgetId, BudgetAccessLevel Access)
{
    public bool CanEdit => Access == BudgetAccessLevel.Edit;

    public static BudgetGrant Of(Guid budgetId, bool canEdit) => new(budgetId, BudgetAccessLevels.Of(canEdit));
}

/// <summary>One entry of the <c>budgets</c> list in a request. Both fields must be there: a missing one is refused, never guessed.</summary>
public sealed record BudgetGrantInput(Guid? BudgetId, BudgetAccessLevel? Access);

/// <summary>The budgets given to people and invites: the one judge of a request's list, and the reads, in budget id order.</summary>
public static class BudgetGrants
{
    /// <summary>
    /// The request's list in budget id order, or the 400 that refuses it whole: a missing list (where one is required), an entry
    /// that names no budget or no access, a budget named twice, a budget that does not exist, and any body still carrying the
    /// <c>budgetIds</c> of before 4.39, which a page open since before an upgrade sends.
    /// </summary>
    public static async Task<(List<BudgetGrant> Budgets, IResult? Refused)> JudgeAsync(AppDbContext db, List<BudgetGrantInput?>? budgets, JsonElement budgetIds,
        bool required, CancellationToken ct)
    {
        // A field left out reads as undefined; one sent as null does not, and is still the old contract.
        if (budgetIds.ValueKind != JsonValueKind.Undefined) return Refuse("This page is from before an update. Reload it and try again.");
        if (budgets is null) return required ? Refuse("Say which budgets: budgets is required, and may be empty for none.") : ([], null);

        var grants = new List<BudgetGrant>();
        foreach (var entry in budgets)
        {
            if (entry is not { BudgetId: { } budgetId, Access: { } access }) return Refuse("Each budget needs its id and its access, view or edit.");
            grants.Add(new BudgetGrant(budgetId, access));
        }
        var ids = grants.Select(g => g.BudgetId).ToHashSet();
        if (ids.Count != grants.Count) return Refuse("Name each budget once only.");
        if (await BudgetsFeature.UnknownBudgetAsync(db, ids, ct) is { } unknown) return ([], unknown);
        return (InOrder(grants, g => g), null);
    }

    public static async Task<List<BudgetGrant>> OfUserAsync(AppDbContext db, Guid userId, CancellationToken ct) =>
        InOrder(await db.Set<BudgetAccess>().AsNoTracking().Where(a => a.UserId == userId).Select(a => new { a.BudgetId, a.CanEdit }).ToListAsync(ct),
            a => BudgetGrant.Of(a.BudgetId, a.CanEdit));

    public static async Task<List<BudgetGrant>> OfInviteAsync(AppDbContext db, Guid inviteId, CancellationToken ct) =>
        InOrder(await db.Set<InviteBudget>().AsNoTracking().Where(b => b.InviteId == inviteId).Select(b => new { b.BudgetId, b.CanEdit }).ToListAsync(ct),
            b => BudgetGrant.Of(b.BudgetId, b.CanEdit));

    /// <summary>Sorted in memory, so the order does not depend on how the database compares ids.</summary>
    public static List<BudgetGrant> InOrder<T>(IEnumerable<T> rows, Func<T, BudgetGrant> grant) => rows.Select(grant).OrderBy(g => g.BudgetId).ToList();

    private static (List<BudgetGrant>, IResult?) Refuse(string detail) =>
        ([], AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Check the details", detail));
}
