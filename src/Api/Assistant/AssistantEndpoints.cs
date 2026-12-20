using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Budgeting.Api.Scheduled;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Assistant;

/// <summary>The key as Budget settings shows it; never the key itself. With no key that works, <c>KeyId</c> is null.</summary>
public sealed record AssistantView(
    Guid? KeyId, string Address, string AddressWords, AssistantReach Reach, bool IncludePayees, bool MayChange, DateOnly? MadeOn, string? MadeBy, DateOnly? LastUsedOn);

/// <summary>
/// <c>Replaces</c>: the key the person was shown, or null when they were shown none (Turn on), and only then <c>IncludePayees</c>
/// and <c>MayChange</c> (docs/SPEC.md 4.42).
/// </summary>
public sealed record AssistantKeyInput(Guid? Replaces, bool? IncludePayees, bool? MayChange, string? CurrentPassword);

public sealed record AssistantPayeesInput(Guid? KeyId, bool? IncludePayees, string? CurrentPassword);

/// <summary>Whether the assistant may categorise and approve what is waiting (docs/SPEC.md 4.42), for the key the person was shown.</summary>
public sealed record AssistantChangesInput(Guid? KeyId, bool? MayChange, string? CurrentPassword);

/// <summary>The one answer that ever carries the key.</summary>
public sealed record AssistantKeyMadeView(string Key, AssistantView Assistant);

/// <summary>
/// Making, changing and stopping a budget's assistant key (docs/SPEC.md 4.40), administrators only. Every change names the key
/// the person was shown, so a stale page neither stops a key they never saw nor widens what it may read. Making a key and
/// turning payees on add a way in: they need a fresh sign-in and check the administrators' roster at the revision read.
/// </summary>
internal static class AssistantEndpoints
{
    public const string ChangedCode = "assistant_changed";
    public const string ChangedWords = "This was changed while you were looking at it. Nothing was saved.";
    public const string NeedsPayeesCode = "assistant_needs_payees";
    public const string NeedsPayeesWords = "The assistant can categorise and approve only while it reads payees and notes. Include them first.";

    private const int DeleteTries = 20;

    public static void Map(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("/assistant").AddEndpointFilter<ApiErrorFilter>().AddEndpointFilter<AssistantAdminFilter>();
        group.MapGet("", async (HttpContext http, AppDbContext db, CurrentBudget current, CancellationToken ct) => await ViewAsync(http, db, current, ct));
        group.MapPost("/key", MakeAsync);
        group.MapPut("/payees", SetPayeesAsync);
        group.MapPut("/changes", SetChangesAsync);
        group.MapDelete("", TurnOffAsync);
    }

    private static async Task<AssistantView> ViewAsync(HttpContext http, AppDbContext db, CurrentBudget current, CancellationToken ct)
    {
        var working = await AssistantKeys.OfBudgetAsync(db, current.Required, ct);
        var reach = AssistantAddress.ReachOf(http.Request);
        return new AssistantView(working?.Key.KeyId, AssistantAddress.Of(http.Request), AssistantAddress.Words(reach), reach,
            working?.Key.IncludePayees ?? false, working?.Key.MayChange ?? false, working?.Key.MadeOn, working?.MadeBy, working?.Key.LastUsedOn);
    }

    private static async Task<IResult> MakeAsync(AssistantKeyInput body, HttpContext http, AppDbContext db, CurrentBudget current,
        SignInSettingsService settings, FreshSignIn fresh, TimeProvider clock, CancellationToken ct)
    {
        await AdminRosterGuard.CheckAsync(db, ct);
        if (await AdminRosterGuard.ActingAdminAsync(http, db, ct) is { } demoted) return demoted;
        var budgetId = current.Required;
        var (row, working) = await ReadAsync(db, budgetId, ct);
        if (body.Replaces != working?.KeyId) return Changed();
        if (body.Replaces is null && body.IncludePayees is null) throw ApiProblem.BadInput("includePayees is required: true or false.");
        if (body.Replaces is not null && body.IncludePayees is not null)
            throw ApiProblem.BadInput("includePayees is not taken with replaces: a new key reads what the old one could.");
        // Taken and required exactly when includePayees is (docs/SPEC.md 4.42): a new key keeps the stored setting.
        if (body.Replaces is null && body.MayChange is null) throw ApiProblem.BadInput("mayChange is required: true or false.");
        if (body.Replaces is not null && body.MayChange is not null)
            throw ApiProblem.BadInput("mayChange is not taken with replaces: a new key may do what the old one could.");
        if (body.MayChange == true && body.IncludePayees == false)
            throw ApiProblem.BadInput("mayChange needs includePayees: the assistant categorises from payees and notes.");
        if (await UserEndpoints.RequireFreshSignInAsync(http, db, settings, fresh, body.CurrentPassword, ct) is { } refused) return refused;

        var by = AuthPrincipal.UserId(http.User)!.Value;
        var epoch = await db.Set<User>().Where(u => u.Id == by).Select(u => u.InviteEpoch).SingleAsync(ct);
        var key = AssistantKeyText.New();
        if (row is null)
        {
            row = new AssistantKey { BudgetId = budgetId, KeyHash = "" };
            db.Add(row);
        }
        row.KeyId = Guid.NewGuid();
        row.KeyHash = AssistantKeyText.Hash(key);
        row.IncludePayees = body.IncludePayees ?? row.IncludePayees;
        row.MayChange = body.MayChange ?? row.MayChange;
        row.CreatedByUserId = by;
        row.CreatorEpoch = epoch;
        row.MadeOn = clock.Today();
        row.LastUsedOn = null;
        if (await SaveAsync(db, ct) is { } clash) return clash;
        AppEvents.AssistantKeyMade(AppEvents.Logger(http, AppEvents.AssistantCategory), budgetId, replaced: body.Replaces is not null, by);
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new AssistantKeyMadeView(key, await ViewAsync(http, db, current, ct)));
    }

    private static async Task<IResult> SetPayeesAsync(AssistantPayeesInput body, HttpContext http, AppDbContext db, CurrentBudget current,
        SignInSettingsService settings, FreshSignIn fresh, CancellationToken ct)
    {
        var wanted = body.IncludePayees ?? throw ApiProblem.BadInput("includePayees is required: true or false.");
        // Judged from the body alone, before anything is read: turning payees on adds a way in, turning them off only takes away.
        if (wanted)
        {
            await AdminRosterGuard.CheckAsync(db, ct);
            if (await AdminRosterGuard.ActingAdminAsync(http, db, ct) is { } demoted) return demoted;
        }
        var budgetId = current.Required;
        var (row, working) = await ReadAsync(db, budgetId, ct);
        if (row is null || working is null || body.KeyId != working.KeyId) return Changed();
        if (row.IncludePayees == wanted) return Results.Ok(await ViewAsync(http, db, current, ct));
        if (wanted && await UserEndpoints.RequireFreshSignInAsync(http, db, settings, fresh, body.CurrentPassword, ct) is { } refused) return refused;

        row.IncludePayees = wanted;
        // Categorising and approving needs payees (docs/SPEC.md 4.42): turning them off turns it off in the same save.
        var changesOff = !wanted && row.MayChange;
        if (!wanted) row.MayChange = false;
        if (await SaveAsync(db, ct) is { } clash) return clash;
        var logger = AppEvents.Logger(http, AppEvents.AssistantCategory);
        AppEvents.AssistantPayeesChanged(logger, budgetId, wanted ? "on" : "off", AuthPrincipal.UserId(http.User));
        if (changesOff) AppEvents.AssistantChangesAllowed(logger, budgetId, "off", AuthPrincipal.UserId(http.User));
        return Results.Ok(await ViewAsync(http, db, current, ct));
    }

    /// <summary>
    /// Lets the assistant categorise and approve what is waiting, or stops it (docs/SPEC.md 4.42). Turning it on follows turning
    /// payees on: the roster check and the acting administrator before anything is read, the key named by its id, and a fresh
    /// sign-in; it needs payees, 409 <c>assistant_needs_payees</c> otherwise. Turning it off needs none of that.
    /// </summary>
    private static async Task<IResult> SetChangesAsync(AssistantChangesInput body, HttpContext http, AppDbContext db, CurrentBudget current,
        SignInSettingsService settings, FreshSignIn fresh, CancellationToken ct)
    {
        var wanted = body.MayChange ?? throw ApiProblem.BadInput("mayChange is required: true or false.");
        // Judged from the body alone, before anything is read: turning it on adds a way in, turning it off only takes away.
        if (wanted)
        {
            await AdminRosterGuard.CheckAsync(db, ct);
            if (await AdminRosterGuard.ActingAdminAsync(http, db, ct) is { } demoted) return demoted;
        }
        var budgetId = current.Required;
        var (row, working) = await ReadAsync(db, budgetId, ct);
        if (row is null || working is null || body.KeyId != working.KeyId) return Changed();
        if (row.MayChange == wanted) return Results.Ok(await ViewAsync(http, db, current, ct));
        if (wanted && !row.IncludePayees)
            return Results.Problem(title: "Not saved", detail: NeedsPayeesWords, statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["code"] = NeedsPayeesCode });
        if (wanted && await UserEndpoints.RequireFreshSignInAsync(http, db, settings, fresh, body.CurrentPassword, ct) is { } refused) return refused;

        row.MayChange = wanted;
        if (await SaveAsync(db, ct) is { } clash) return clash;
        AppEvents.AssistantChangesAllowed(AppEvents.Logger(http, AppEvents.AssistantCategory), budgetId, wanted ? "on" : "off", AuthPrincipal.UserId(http.User));
        return Results.Ok(await ViewAsync(http, db, current, ct));
    }

    /// <summary>
    /// Off is always safe to ask for: it names no key, and one changed meanwhile is read again and removed. A row that no longer
    /// works goes too.
    /// </summary>
    private static async Task<IResult> TurnOffAsync(HttpContext http, AppDbContext db, CurrentBudget current, CancellationToken ct)
    {
        var budgetId = current.Required;
        for (var attempt = 1; await db.Set<AssistantKey>().SingleOrDefaultAsync(k => k.BudgetId == budgetId, ct) is { } row; attempt++)
        {
            db.Remove(row);
            try
            {
                await db.SaveChangesAsync(ct);
                AppEvents.AssistantTurnedOff(AppEvents.Logger(http, AppEvents.AssistantCategory), budgetId, AuthPrincipal.UserId(http.User));
                break;
            }
            catch (DbUpdateConcurrencyException) when (attempt < DeleteTries)
            {
                db.ChangeTracker.Clear();
            }
        }
        return Results.NoContent();
    }

    /// <summary>
    /// The stored row, tracked, whose tokens the save checks, and the same row when it is a key that works. Read in that order,
    /// and the second counts only when it is still the first, so what was judged is what the save is conditional on.
    /// </summary>
    private static async Task<(AssistantKey? Row, AssistantKey? Working)> ReadAsync(AppDbContext db, Guid budgetId, CancellationToken ct)
    {
        var row = await db.Set<AssistantKey>().SingleOrDefaultAsync(k => k.BudgetId == budgetId, ct);
        var works = row is not null && (await AssistantKeys.OfBudgetAsync(db, budgetId, ct))?.Key.KeyId == row.KeyId;
        return (row, works ? row : null);
    }

    /// <summary>Null when saved. A roster clash is the administrators' 409; any other lost race is <see cref="Changed"/>.</summary>
    private static async Task<IResult?> SaveAsync(AppDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateConcurrencyException ex) when (ex.Entries.Any(e => e.Entity is AdminRoster))
        {
            return AdminRosterGuard.Conflict();
        }
        catch (DbUpdateException ex) when (!Budget.BudgetService.IsDatabaseBusy(ex))
        {
            return Changed(); // replaced, turned off or made by someone else between the read and the save, or the budget deleted
        }
    }

    private static IResult Changed() =>
        Results.Problem(title: "Not saved", detail: ChangedWords, statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["code"] = ChangedCode });
}

/// <summary>Administrators only, judged after <c>BudgetAccessFilter</c> so a non-member still gets the 404 of a budget that does not exist.</summary>
internal sealed class AssistantAdminFilter : IEndpointFilter
{
    public const string Words = "Only an administrator can manage the AI assistant.";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
        if (!(await authorization.AuthorizeAsync(http.User, AuthNames.AdminPolicy)).Succeeded)
            return Results.Problem(title: "Forbidden", detail: Words, statusCode: StatusCodes.Status403Forbidden);
        return await next(context);
    }
}
