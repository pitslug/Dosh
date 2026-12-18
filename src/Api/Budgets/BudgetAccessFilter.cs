using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Budgets;

/// <summary>
/// Guards every <c>/api/budgets/{budgetId}</c> route (docs/SPEC.md 4.10). Reads <c>budgetId</c> from the route as text,
/// continues only if that budget exists and the caller may see it, and then sets <see cref="CurrentBudget"/>. Otherwise
/// it answers the one 404 itself, never by throwing: an unknown budget, a budget the caller may not see and a malformed
/// id get the same status and body, so a member cannot learn which budgets exist.
/// </summary>
public sealed class BudgetAccessFilter : IEndpointFilter
{
    public const string NotFoundCode = "budget_not_found";
    public const string NotFoundTitle = "Budget not found";
    public const string NotFoundDetail = "There is no such budget, or you do not have access to it.";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var text = http.Request.RouteValues["budgetId"] as string;
        if (!Guid.TryParse(text, out var budgetId) || budgetId == Guid.Empty) return NotFound();

        var db = http.RequestServices.GetRequiredService<AppDbContext>();
        if (!await BudgetVisibility.CanSeeAsync(db, http.User, budgetId, http.RequestAborted)) return NotFound();

        http.RequestServices.GetRequiredService<CurrentBudget>().Set(budgetId);
        return await next(context);
    }

    public static IResult NotFound() =>
        Results.Problem(title: NotFoundTitle, detail: NotFoundDetail, statusCode: StatusCodes.Status404NotFound,
            extensions: new Dictionary<string, object?> { ["code"] = NotFoundCode });
}

/// <summary>
/// Who may see a budget. An admin (decided as <see cref="AuthNames.AdminPolicy"/> decides it: the role claim, which
/// cookie validation rebuilds from the user row on every request) sees every budget; anyone else only a budget a
/// <see cref="BudgetAccess"/> row gives them. Read on every request; nothing is cached.
/// </summary>
public static class BudgetVisibility
{
    public static bool IsAdmin(System.Security.Claims.ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && user.IsInRole(AuthNames.AdminRole);

    public static async Task<bool> CanSeeAsync(AppDbContext db, System.Security.Claims.ClaimsPrincipal user, Guid budgetId, CancellationToken ct)
    {
        if (!await db.Set<Budget>().AnyAsync(b => b.Id == budgetId, ct)) return false;
        if (IsAdmin(user)) return true;
        if (AuthPrincipal.UserId(user) is not Guid userId) return false;
        return await db.Set<BudgetAccess>().AnyAsync(a => a.UserId == userId && a.BudgetId == budgetId, ct);
    }

    /// <summary>
    /// Whether the person can see a budget other than <paramref name="budgetId"/> that was created before <paramref name="createdAt"/>
    /// (Getting started, docs/SPEC.md 4.38: they have been here before). One query; the times are compared in memory, as sqlite
    /// needs.
    /// </summary>
    public static async Task<bool> SeesEarlierAsync(AppDbContext db, System.Security.Claims.ClaimsPrincipal user, Guid budgetId, DateTimeOffset createdAt)
    {
        List<DateTimeOffset> created;
        if (IsAdmin(user))
            created = await db.Set<Budget>().Where(b => b.Id != budgetId).Select(b => b.CreatedAt).ToListAsync();
        else if (AuthPrincipal.UserId(user) is Guid userId)
            created = await db.Set<Budget>().Where(b => b.Id != budgetId && db.Set<BudgetAccess>().Any(a => a.UserId == userId && a.BudgetId == b.Id))
                .Select(b => b.CreatedAt).ToListAsync();
        else return false;
        return created.Any(c => c < createdAt);
    }
}
