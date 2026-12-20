using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Budgets;

/// <summary>
/// Guards every <c>/api/budgets/{budgetId}</c> route (docs/SPEC.md 4.10). Reads <c>budgetId</c> from the route as text,
/// continues only if that budget exists and the caller may see it, and then sets <see cref="CurrentBudget"/>. Otherwise
/// it answers the one 404 itself, never by throwing: an unknown budget, a budget the caller may not see and a malformed
/// id get the same status and body, so a member cannot learn which budgets exist. Someone who can only view the budget is let
/// on only to an endpoint open to a viewer (<see cref="ViewerEndpoints.IsOpen"/>, docs/SPEC.md 4.39); anything else is the one
/// 403, and no handler runs.
/// </summary>
public sealed class BudgetAccessFilter : IEndpointFilter
{
    public const string NotFoundCode = "budget_not_found";
    public const string NotFoundTitle = "Budget not found";
    public const string NotFoundDetail = "There is no such budget, or you do not have access to it.";

    public const string ViewOnlyCode = "budget_view_only";
    public const string ViewOnlyTitle = "View only";
    public const string ViewOnlyDetail = "You can only view this budget.";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var text = http.Request.RouteValues["budgetId"] as string;
        if (!Guid.TryParse(text, out var budgetId) || budgetId == Guid.Empty) return NotFound();

        var db = http.RequestServices.GetRequiredService<AppDbContext>();
        if (await BudgetVisibility.AccessAsync(db, http.User, budgetId, http.RequestAborted) is not { } access) return NotFound();
        if (access != BudgetAccessLevel.Edit && !ViewerEndpoints.IsOpen(http.GetEndpoint())) return ViewOnly();

        http.RequestServices.GetRequiredService<CurrentBudget>().Set(budgetId);
        return await next(context);
    }

    public static IResult NotFound() =>
        Results.Problem(title: NotFoundTitle, detail: NotFoundDetail, statusCode: StatusCodes.Status404NotFound,
            extensions: new Dictionary<string, object?> { ["code"] = NotFoundCode });

    private static IResult ViewOnly() =>
        Results.Problem(title: ViewOnlyTitle, detail: ViewOnlyDetail, statusCode: StatusCodes.Status403Forbidden,
            extensions: new Dictionary<string, object?> { ["code"] = ViewOnlyCode });
}

/// <summary>
/// Who may see a budget, and who may change it. An admin (decided as <see cref="AuthNames.AdminPolicy"/> decides it: the role claim, which
/// cookie validation rebuilds from the user row on every request) sees and may change every budget, whatever rows
/// they have; anyone else only a budget a <see cref="BudgetAccess"/> row gives them, as that row says. Read on every request;
/// nothing is cached.
/// </summary>
public static class BudgetVisibility
{
    public static bool IsAdmin(System.Security.Claims.ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && user.IsInRole(AuthNames.AdminRole);

    /// <summary>What the caller may do with this budget, or null when they may not see it (or there is no such budget).</summary>
    public static async Task<BudgetAccessLevel?> AccessAsync(AppDbContext db, System.Security.Claims.ClaimsPrincipal user, Guid budgetId, CancellationToken ct)
    {
        if (!await db.Set<Budget>().AnyAsync(b => b.Id == budgetId, ct)) return null;
        if (IsAdmin(user)) return BudgetAccessLevel.Edit;
        if (AuthPrincipal.UserId(user) is not Guid userId) return null;
        var canEdit = await db.Set<BudgetAccess>().Where(a => a.UserId == userId && a.BudgetId == budgetId).Select(a => (bool?)a.CanEdit).SingleOrDefaultAsync(ct);
        return canEdit is { } yes ? BudgetAccessLevels.Of(yes) : null;
    }
}
