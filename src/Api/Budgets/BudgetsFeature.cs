using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Budgets;

/// <summary>
/// The instance endpoints for budgets (docs/SPEC.md 4.10): list, create, rename and delete budgets, and choose which
/// budgets a person may see. Budget data itself is reached only under <c>/api/budgets/{budgetId}</c>.
/// </summary>
public sealed class BudgetsFeature : IFeature
{
    /// <summary><see cref="ImportSourceId"/>: the source plan the budget was imported from, null if never imported (SPEC 4.11).</summary>
    public sealed record BudgetView(Guid Id, string Name, DayOfWeek WeekCountWeekday, DateTimeOffset CreatedAt, string? ImportSourceId)
    {
        public static BudgetView From(Budget b) => new(b.Id, b.Name, b.WeekCountWeekday, b.CreatedAt, b.ImportSourceId);
    }

    public sealed record BudgetNameRequest(string? Name);
    public sealed record DeleteBudgetRequest(string? ConfirmName, string? CurrentPassword);
    public sealed record UserBudgetsRequest(List<Guid>? BudgetIds, string? CurrentPassword);

    public void AddServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddScoped<BudgetRemoval>();

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        var budgets = api.MapGroup("/budgets");
        budgets.MapGet("", ListAsync);
        budgets.MapPost("", CreateAsync).RequireAuthorization(AuthNames.AdminPolicy);
        budgets.MapPatch("/{id:guid}", RenameAsync).RequireAuthorization(AuthNames.AdminPolicy);
        budgets.MapDelete("/{id:guid}", DeleteAsync).RequireAuthorization(AuthNames.AdminPolicy);

        api.MapPut("/users/{id:guid}/budgets", SetUserBudgetsAsync).RequireAuthorization(AuthNames.AdminPolicy);
    }

    /// <summary>The budgets the caller may see, by name: every budget for an admin, their own for anyone else.</summary>
    private static async Task<List<BudgetView>> ListAsync(HttpContext http, AppDbContext db, CancellationToken ct)
    {
        List<Budget> visible;
        if (BudgetVisibility.IsAdmin(http.User))
        {
            visible = await db.Set<Budget>().AsNoTracking().ToListAsync(ct);
        }
        else
        {
            var userId = AuthPrincipal.UserId(http.User);
            var ids = await db.Set<BudgetAccess>().Where(a => a.UserId == userId).Select(a => a.BudgetId).ToListAsync(ct);
            visible = await db.Set<Budget>().AsNoTracking().Where(b => ids.Contains(b.Id)).ToListAsync(ct);
        }
        // Sorted in memory: CreatedAt is a DateTimeOffset, and the name order should not depend on the database.
        return visible.OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ThenBy(b => b.Id).Select(BudgetView.From).ToList();
    }

    private static async Task<IResult> CreateAsync(BudgetNameRequest body, HttpContext http, AppDbContext db, TimeProvider time, CancellationToken ct)
    {
        if (Budget.ValidateName(body.Name) is { } error) return BadName(error);
        var budget = Budget.Create(body.Name!, time.GetUtcNow());
        if (await db.Set<Budget>().AnyAsync(b => b.NormalisedName == budget.NormalisedName, ct)) return NameTaken();
        db.Add(budget);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (!Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(ex))
        {
            return NameTaken(); // created by a concurrent request between the check and the insert
        }
        AppEvents.BudgetCreated(AppEvents.Logger(http, AppEvents.BudgetsCategory), budget.Id, AuthPrincipal.UserId(http.User));
        return Results.Created($"/api/budgets/{budget.Id}", BudgetView.From(budget));
    }

    private static async Task<IResult> RenameAsync(Guid id, BudgetNameRequest body, AppDbContext db, CancellationToken ct)
    {
        var budget = await db.Set<Budget>().SingleOrDefaultAsync(b => b.Id == id, ct);
        if (budget is null) return NoSuchBudget();
        if (Budget.ValidateName(body.Name) is { } error) return BadName(error);
        var normalised = Budget.Normalise(body.Name!);
        if (await db.Set<Budget>().AnyAsync(b => b.Id != id && b.NormalisedName == normalised, ct)) return NameTaken();
        budget.Name = body.Name!.Trim();
        budget.NormalisedName = normalised;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return NoSuchBudget(); // deleted by another request between loading and saving
        }
        catch (DbUpdateException ex) when (!Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(ex))
        {
            return NameTaken();
        }
        return Results.Ok(BudgetView.From(budget));
    }

    /// <summary>
    /// Removes the budget and everything in it, including reconciled and imported transactions, so it is guarded three
    /// ways: admin only, a fresh sign-in, and <c>confirmName</c> equal to the budget's name exactly.
    /// </summary>
    private static async Task<IResult> DeleteAsync(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DeleteBudgetRequest? body,
        HttpContext http, AppDbContext db, SignInSettingsService settings, FreshSignIn fresh, BudgetRemoval removal,
        ILogger<BudgetRemoval> logger, CancellationToken ct)
    {
        var budget = await db.Set<Budget>().AsNoTracking().SingleOrDefaultAsync(b => b.Id == id, ct);
        if (budget is null) return NoSuchBudget();
        if (!string.Equals(body?.ConfirmName, budget.Name, StringComparison.Ordinal))
            return AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Check the name",
                "Type the budget's name exactly as it is shown to confirm deleting it.");
        if (await UserEndpoints.RequireFreshSignInAsync(http, db, settings, fresh, body?.CurrentPassword, ct) is { } refused) return refused;

        if (!await removal.DeleteAsync(id, ct))
            return AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Not deleted",
                "The budget could not be deleted because something changed at the same time. Nothing was removed; try again.");
        AppEvents.BudgetDeleted(logger, id, AuthPrincipal.UserId(http.User));
        return Results.NoContent();
    }

    /// <summary>
    /// Replaces the budgets a person has been given. Adding any needs a fresh sign-in, or a stolen admin session could
    /// give a second account lasting sight of every budget; a change that only takes budgets away needs none.
    /// </summary>
    private static async Task<IResult> SetUserBudgetsAsync(Guid id, UserBudgetsRequest body, HttpContext http, AppDbContext db,
        SignInSettingsService settings, FreshSignIn fresh, CancellationToken ct)
    {
        var user = await db.Set<User>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return AuthEndpoints.Problem(StatusCodes.Status404NotFound, "Not found", "There is no such user.");
        if (body.BudgetIds is null) return AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Check the details", "budgetIds is required; send [] for none.");

        var wanted = body.BudgetIds.Distinct().ToList();
        if (await UnknownBudgetAsync(db, wanted, ct) is { } unknown) return unknown;

        var current = await db.Set<BudgetAccess>().Where(a => a.UserId == id).ToListAsync(ct);
        var adding = wanted.Except(current.Select(a => a.BudgetId)).ToList();
        if (adding.Count > 0 && await UserEndpoints.RequireFreshSignInAsync(http, db, settings, fresh, body.CurrentPassword, ct) is { } refused)
            return refused;

        db.RemoveRange(current.Where(a => !wanted.Contains(a.BudgetId)));
        db.AddRange(adding.Select(budgetId => new BudgetAccess { UserId = id, BudgetId = budgetId }));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (!Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(ex))
        {
            // A budget was deleted, or another change to this person's budgets was saved, in the same instant.
            return TryAgain();
        }
        var logger = AppEvents.Logger(http, AppEvents.PeopleCategory);
        var by = AuthPrincipal.UserId(http.User);
        foreach (var budgetId in adding) AppEvents.BudgetGiven(logger, id, budgetId, by);
        foreach (var removed in current.Where(a => !wanted.Contains(a.BudgetId))) AppEvents.BudgetTaken(logger, id, removed.BudgetId, by);
        return Results.Ok(UserEndpoints.UserResponse.From(user, settings.Current, wanted.Order().ToList()));
    }

    /// <summary>A 400 naming the first id that is not a budget, or null when every id is one.</summary>
    internal static async Task<IResult?> UnknownBudgetAsync(AppDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return null;
        var known = await db.Set<Budget>().Where(b => ids.Contains(b.Id)).Select(b => b.Id).ToListAsync(ct);
        var missing = ids.FirstOrDefault(i => !known.Contains(i));
        return known.Count == ids.Distinct().Count() ? null
            : AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Check the details", $"There is no budget with id {missing}.");
    }

    /// <summary>The 409 for a save that lost a race with another change (such as a budget being deleted). Nothing was saved.</summary>
    internal static IResult TryAgain() =>
        AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Not saved",
            "This clashed with another change saved at the same time. Nothing was saved; try again.");

    private static IResult BadName(string error) => AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Check the name", error);

    private static IResult NameTaken() =>
        AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Name in use", "Another budget already has that name.");

    private static IResult NoSuchBudget() =>
        AuthEndpoints.Problem(StatusCodes.Status404NotFound, "Not found", "There is no such budget.");
}
