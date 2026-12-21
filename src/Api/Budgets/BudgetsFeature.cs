using System.Text.Json;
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
    /// <remarks><see cref="CanEdit"/>: whether the caller may change the budget (SPEC 4.39); always true for an admin.</remarks>
    public sealed record BudgetView(Guid Id, string Name, DayOfWeek WeekCountWeekday, DateTimeOffset CreatedAt, string? ImportSourceId, bool CanEdit)
    {
        public static BudgetView From(Budget b, bool canEdit) => new(b.Id, b.Name, b.WeekCountWeekday, b.CreatedAt, b.ImportSourceId, canEdit);
    }

    /// <summary>The answer to creating a budget: the budget, and with <c>from</c> what it took from the other (docs/SPEC.md 4.43).</summary>
    public sealed record CreatedBudgetView(Guid Id, string Name, DayOfWeek WeekCountWeekday, DateTimeOffset CreatedAt, string? ImportSourceId, bool CanEdit,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] CopiedCounts? Copied);

    public sealed record BudgetNameRequest(string? Name);

    /// <summary><see cref="From"/>: the budget to start from and what to keep of it (docs/SPEC.md 4.43); left out, the budget starts empty.</summary>
    public sealed record CreateBudgetRequest(string? Name, CopyFromInput? From);
    public sealed record DeleteBudgetRequest(string? ConfirmName, string? CurrentPassword);

    /// <summary><see cref="BudgetIds"/> is the contract from before access had levels: read only so that a body still carrying it is refused.</summary>
    public sealed record UserBudgetsRequest(List<BudgetGrantInput?>? Budgets, JsonElement BudgetIds, string? CurrentPassword);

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
        Dictionary<Guid, bool>? given = null; // null for an admin, who may change every budget whatever rows they have
        if (BudgetVisibility.IsAdmin(http.User))
        {
            visible = await db.Set<Budget>().AsNoTracking().ToListAsync(ct);
        }
        else
        {
            var userId = AuthPrincipal.UserId(http.User);
            given = await db.Set<BudgetAccess>().AsNoTracking().Where(a => a.UserId == userId).ToDictionaryAsync(a => a.BudgetId, a => a.CanEdit, ct);
            var ids = given.Keys.ToList();
            visible = await db.Set<Budget>().AsNoTracking().Where(b => ids.Contains(b.Id)).ToListAsync(ct);
        }
        // Sorted in memory: CreatedAt is a DateTimeOffset, and the name order should not depend on the database.
        return visible.OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ThenBy(b => b.Id).Select(b => BudgetView.From(b, given?[b.Id] ?? true)).ToList();
    }

    /// <summary>
    /// Creates a budget, empty or from another (docs/SPEC.md 4.43). With <c>from</c> the source is read by
    /// <see cref="BudgetCopy.ReadAsync"/> in a scope of its own and the budget and the copy are written by
    /// <see cref="BudgetCopy.WriteAsync"/> in another, in one save; this request's own budget is never set. Only a clash on the
    /// budget-name index is 409; any other failed save is a 500 and leaves no budget.
    /// </summary>
    private static async Task<IResult> CreateAsync(CreateBudgetRequest body, HttpContext http, AppDbContext db, TimeProvider time, IServiceProvider services,
        CancellationToken ct)
    {
        if (Budget.ValidateName(body.Name) is { } error) return BadName(error);
        if (body.From is { } from)
        {
            if (from.BudgetId is null) return CheckFrom("Choose the budget to start from.");
            if (from.Categories != true && from.Payees != true)
                return CheckFrom("Choose what to keep from the other budget: its categories, its payees or both.");
        }
        var budget = Budget.Create(body.Name!, time.GetUtcNow());
        if (await db.Set<Budget>().AnyAsync(b => b.NormalisedName == budget.NormalisedName, ct)) return NameTaken();

        BudgetTemplate? template = null;
        if (body.From is { BudgetId: Guid sourceId } source)
        {
            template = await BudgetCopy.ReadAsync(services, sourceId, source.Categories == true, source.Payees == true, ct);
            if (template is null) return CheckFrom(SourceGone);
        }
        try
        {
            if (template is null)
            {
                db.Add(budget);
                await db.SaveChangesAsync(ct);
            }
            else await BudgetCopy.WriteAsync(services, budget, template, ct);
        }
        catch (DbUpdateException ex) when (IsNameClash(ex))
        {
            return NameTaken(); // created by a concurrent request between the check and the insert
        }
        var logger = AppEvents.Logger(http, AppEvents.BudgetsCategory);
        var by = AuthPrincipal.UserId(http.User);
        AppEvents.BudgetCreated(logger, budget.Id, by);
        var copied = template?.Counts;
        if (copied is not null)
            AppEvents.BudgetCopied(logger, budget.Id, body.From!.BudgetId!.Value, body.From.Categories == true, body.From.Payees == true, copied.Groups,
                copied.Categories, copied.Needs, copied.Pays, copied.Payees, copied.Rules, copied.LeftOut, by);
        return Results.Created($"/api/budgets/{budget.Id}",
            new CreatedBudgetView(budget.Id, budget.Name, budget.WeekCountWeekday, budget.CreatedAt, budget.ImportSourceId, CanEdit: true, copied));
    }

    /// <summary>The index that holds one budget per name (<see cref="BudgetConfiguration"/>).</summary>
    private const string NameIndex = "IX_Budgets_NormalisedName";

    /// <summary>
    /// True when the budget-name index refused the save: another budget took the name between the check and the save. Postgres
    /// names the index (SQLSTATE 23505); sqlite names the columns in its message. The whole chain of inner exceptions is searched.
    /// </summary>
    private static bool IsNameClash(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException { SqlState: "23505" } postgres && postgres.ConstraintName == NameIndex) return true;
            if (e is Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 2067 } sqlite && sqlite.Message.Contains("Budgets.NormalisedName", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>The refusal of a source that names no budget (docs/SPEC.md 4.43), in words with no id.</summary>
    public const string SourceGone = "That budget no longer exists.";

    private static IResult CheckFrom(string detail) => AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Check the details", detail);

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
        catch (DbUpdateException ex) when (IsNameClash(ex))
        {
            return NameTaken(); // taken by a concurrent request between the check and the save; anything else is a 500
        }
        return Results.Ok(BudgetView.From(budget, canEdit: true));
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
    /// Replaces the budgets a person has been given and the access to each (docs/SPEC.md 4.39). Giving more than their stored row
    /// gives (a budget, or editing one they could only view) needs a fresh sign-in, or a stolen admin session could give a
    /// second account lasting sight or control of every budget; a change that only lowers or removes needs none. Judged on the
    /// rows whatever the person's role, because an administrator's rows outlive a demotion.
    /// </summary>
    private static async Task<IResult> SetUserBudgetsAsync(Guid id, UserBudgetsRequest body, HttpContext http, AppDbContext db,
        SignInSettingsService settings, FreshSignIn fresh, CancellationToken ct)
    {
        var user = await db.Set<User>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return AuthEndpoints.Problem(StatusCodes.Status404NotFound, "Not found", "There is no such user.");
        var (wanted, bad) = await BudgetGrants.JudgeAsync(db, body.Budgets, body.BudgetIds, required: true, ct);
        if (bad is not null) return bad;

        var current = await db.Set<BudgetAccess>().Where(a => a.UserId == id).ToListAsync(ct);
        var adding = wanted.Where(w => current.All(a => a.BudgetId != w.BudgetId)).ToList();
        var changing = (from a in current join w in wanted on a.BudgetId equals w.BudgetId where a.CanEdit != w.CanEdit select (Row: a, w.CanEdit)).ToList();
        var removing = current.Where(a => wanted.All(w => w.BudgetId != a.BudgetId)).ToList();
        if ((adding.Count > 0 || changing.Any(c => c.CanEdit)) && await UserEndpoints.RequireFreshSignInAsync(http, db, settings, fresh, body.CurrentPassword, ct) is { } refused)
            return refused;

        db.RemoveRange(removing);
        foreach (var (row, canEdit) in changing) row.CanEdit = canEdit; // in place; a row already as wanted is not written
        db.AddRange(adding.Select(w => new BudgetAccess { UserId = id, BudgetId = w.BudgetId, CanEdit = w.CanEdit }));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (!Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(ex))
        {
            // A budget was deleted, or another change to this person's budgets was saved, in the same instant (a row changed here
            // and removed there is a concurrency failure, which is one of these).
            return TryAgain();
        }
        var logger = AppEvents.Logger(http, AppEvents.PeopleCategory);
        var by = AuthPrincipal.UserId(http.User);
        foreach (var given in adding) AppEvents.BudgetGiven(logger, id, given.BudgetId, BudgetAccessLevels.Word(given.CanEdit), by);
        foreach (var (row, canEdit) in changing) AppEvents.BudgetAccessChanged(logger, id, row.BudgetId, BudgetAccessLevels.Word(canEdit), by);
        foreach (var removed in removing) AppEvents.BudgetTaken(logger, id, removed.BudgetId, by);
        return Results.Ok(UserEndpoints.UserResponse.From(user, settings.Current, wanted));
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
