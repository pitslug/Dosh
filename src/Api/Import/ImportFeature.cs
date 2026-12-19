using System.Text.Json;
using System.Text.RegularExpressions;
using Budgeting.Api.Accounts;
using Budgeting.Api.Auth;
using Budgeting.Api.Import.Ynab;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Import;

/// <summary>The body of every import request. The token is only ever in a body, never in a URL.</summary>
public sealed record ImportRequest(string? Token, string? PlanId, string? PlanHash, bool? ReplaceAllocations,
    IReadOnlyList<PaymentCategoryChoice?>? PaymentCategories = null)
{
    /// <summary>Never prints the token (a record's generated form would).</summary>
    public override string ToString() =>
        $"ImportRequest {{ PlanId = {PlanId}, PlanHash = {PlanHash}, ReplaceAllocations = {ReplaceAllocations}, PaymentCategories = {PaymentCategories?.Count ?? 0} }}";
}

public sealed record ImportPlanChoice(string Id, string Name, string? FirstMonth, string? LastMonth);

/// <summary>
/// One import at a time in the instance (SPEC 4.11). In memory, so it assumes one running container, which is how the app
/// is deployed. Always released when the request ends, however it ends.
/// </summary>
public sealed class ImportLock
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public bool TryEnter() => _gate.Wait(0);

    public void Exit() => _gate.Release();
}

public sealed class ImportFeature : IFeature
{
    public const string Busy = "Another import is running. Try again when it has finished.";
    public const string Failed = "The import could not be completed.";
    public const string CannotBePlanned = "The import cannot be planned. Nothing was imported.";
    public const string TryAgain = "This change clashed with another change saved at the same time. Nothing was saved; try again.";

    /// <summary>Problem codes the web client tells apart (with <c>import-stopped</c>, <c>plan-changed</c> and <c>budget_not_found</c>).</summary>
    public const string BusyCode = "import-busy";
    public const string TryAgainCode = "try-again";

    /// <summary>
    /// The unique indexes an apply can race a person's write on: a payee name the plan creates, entered by hand after the
    /// plan was read (the writer never looks a planned name up again). Never widen it to an index a fresh preview would
    /// not get past.
    /// </summary>
    public static readonly IReadOnlyList<(string Index, string Columns)> RacedIndexes =
        [("IX_PayeeNames_BudgetId_NormalisedName", "PayeeNames.BudgetId, PayeeNames.NormalisedName")];

    /// <summary>
    /// True when one of <see cref="RacedIndexes"/> refused the save. Postgres names the index (SQLSTATE 23505); sqlite names
    /// the columns in its message. The whole chain of inner exceptions is searched, since EF Core and the provider each wrap it.
    /// </summary>
    public static bool IsRacedUnique(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException { SqlState: "23505" } postgres && RacedIndexes.Any(i => i.Index == postgres.ConstraintName)) return true;
            if (e is Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 2067 } sqlite
                && RacedIndexes.Any(i => sqlite.Message.Contains(i.Columns, StringComparison.Ordinal))) return true;
        }
        return false;
    }

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<YnabHttpHandlerFactory>();
        services.AddSingleton<ImportLock>();
        services.AddScoped<YnabClient>();
        services.AddScoped<ImportSnapshotLoader>();
        services.AddScoped<ImportWriter>();
        services.AddScoped<YnabImportService>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        // Admin only, judged by the admin policy in a filter that runs after the budget's access filter: a group-level
        // RequireAuthorization would answer a non-member 403 before that filter's 404, and every budget route answers a
        // non-member with the same 404.
        var group = budget.MapGroup("/import/ynab").AddEndpointFilter<AdminOnlyFilter>();
        group.MapPost("/plans", (Delegate)PlansAsync);
        group.MapPost("/preview", (Delegate)PreviewAsync);
        group.MapPost("/apply", (Delegate)ApplyAsync);
    }

    /// <summary>Lets the request on only if <see cref="AuthNames.AdminPolicy"/> passes for the signed-in user.</summary>
    private sealed class AdminOnlyFilter : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        {
            var http = context.HttpContext;
            var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
            if (!(await authorization.AuthorizeAsync(http.User, AuthNames.AdminPolicy)).Succeeded)
                return Results.Problem(title: "Forbidden", detail: "Only an administrator can import.", statusCode: StatusCodes.Status403Forbidden);
            return await next(context);
        }
    }

    private static Task<IResult> PlansAsync(HttpContext http) =>
        HandleAsync(http, locked: false, async (service, request, ct) =>
        {
            var plans = await service.PlansAsync(request, ct);
            AppEvents.ImportPlansListed(Events(http), plans.Count, AuthPrincipal.UserId(http.User));
            return Results.Ok(plans);
        });

    private static Task<IResult> PreviewAsync(HttpContext http) =>
        HandleAsync(http, locked: true, async (service, request, ct) =>
        {
            var report = await service.PreviewAsync(request, ct);
            var c = report.Counts;
            AppEvents.ImportPreviewed(Events(http), c.Accounts.Created, c.Categories.Created, c.Transactions.Created, c.Transactions.Updated,
                c.Transactions.Deleted, report.Unbalanced.Count, AuthPrincipal.UserId(http.User));
            return Results.Ok(report);
        });

    private static Task<IResult> ApplyAsync(HttpContext http) =>
        HandleAsync(http, locked: true, async (service, request, ct) =>
        {
            var result = await service.ApplyAsync(request, ct);
            var by = AuthPrincipal.UserId(http.User);
            if (result is Ok<ImportReport> { Value: { Counts: var c } applied })
                AppEvents.ImportApplied(Events(http), c.Accounts.Created, c.Categories.Created, c.Transactions.Created, c.Transactions.Updated, c.Transactions.Deleted,
                    applied.Unbalanced.Count, by);
            else if (result is ProblemHttpResult problem)
                AppEvents.ImportRefused(Events(http), problem.StatusCode, (problem.ProblemDetails.Extensions.TryGetValue("code", out var code) ? code?.ToString() : null), by);
            return result;
        });

    private static ILogger Events(HttpContext http) => AppEvents.Logger(http, AppEvents.ImportCategory);

    /// <summary>
    /// Every exception is caught here and only its type is logged, so nothing unhandled reaches the host's logger and no
    /// message (which could carry provider data) is written anywhere. The lock is released however the request ends.
    /// </summary>
    private static async Task<IResult> HandleAsync(HttpContext http, bool locked, Func<YnabImportService, ImportRequest, CancellationToken, Task<IResult>> work)
    {
        var services = http.RequestServices;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(AppEvents.ImportCategory);
        var gate = services.GetRequiredService<ImportLock>();
        var entered = false;
        try
        {
            var request = await ReadBodyAsync(http);
            if (locked)
            {
                if (!gate.TryEnter())
                {
                    AppEvents.ImportRefused(logger, StatusCodes.Status409Conflict, BusyCode, AuthPrincipal.UserId(http.User));
                    return Problem(StatusCodes.Status409Conflict, "Not allowed", Busy, BusyCode);
                }
                entered = true;
            }
            return await work(services.GetRequiredService<YnabImportService>(), request, http.RequestAborted);
        }
        catch (ApiProblem problem)
        {
            AppEvents.ImportRefused(logger, problem.Status, problem.Code, AuthPrincipal.UserId(http.User));
            return problem.Code is null
                ? Problem(problem.Status, problem.Title, problem.Message)
                : Results.Problem(title: problem.Title, detail: problem.Message, statusCode: problem.Status,
                    extensions: new Dictionary<string, object?> { ["code"] = problem.Code });
        }
        catch (ImportStoppedException stopped)
        {
            AppEvents.ImportStopped(logger, "import-stopped", AuthPrincipal.UserId(http.User));
            return Results.Problem(title: "Not allowed", detail: stopped.Message, statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["code"] = "import-stopped" });
        }
        catch (ImportCannotBePlannedException notPlanned)
        {
            logger.LogError("An import could not be planned ({FailureType}).", notPlanned.InnerType);
            return Problem(StatusCodes.Status500InternalServerError, "Import failed", CannotBePlanned);
        }
        // Only a clash with another change is worth trying again: a held row changed under it, the database could not
        // serialise it (SQLSTATE 40001, searched through the inner exceptions as BudgetService does), or a unique index the
        // apply can race a person's write on refused it (IsRacedUnique). Any other database failure (a value too long, say)
        // is the 500 below.
        catch (Exception busy) when (Budget.BudgetService.IsDatabaseBusy(busy))
        {
            // A lock wait that ran out: nothing was saved and no other change clashed (docs/SPEC.md 4.33).
            logger.LogWarning("An import waited too long for the database ({FailureType}).", busy.GetType().Name);
            return Problem(StatusCodes.Status409Conflict, "Not allowed", ApiProblem.DatabaseBusyDetail, ApiProblem.DatabaseBusyCode);
        }
        catch (Exception clash) when (clash is DbUpdateConcurrencyException || Budget.BudgetService.IsSerialisationClash(clash) || IsRacedUnique(clash))
        {
            logger.LogWarning("An import clashed with another change ({FailureType}).", clash.GetType().Name);
            return Problem(StatusCodes.Status409Conflict, "Not allowed", TryAgain, TryAgainCode);
        }
        catch (Exception ex)
        {
            logger.LogError("An import failed ({FailureType}).", ex.GetType().Name);
            return Problem(StatusCodes.Status500InternalServerError, "Import failed", Failed);
        }
        finally
        {
            if (entered) gate.Exit();
        }
    }

    private static IResult Problem(int status, string title, string detail) => Results.Problem(title: title, detail: detail, statusCode: status);

    private static IResult Problem(int status, string title, string detail, string code) =>
        Results.Problem(title: title, detail: detail, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });

    private const int MaxBodyBytes = 16 * 1024;

    private static readonly JsonSerializerOptions BodyOptions = new(JsonSerializerDefaults.Web) { MaxDepth = 4 };

    /// <summary>Reads the small JSON body by hand, so a malformed body is answered here and never reaches a binder's log line.</summary>
    private static async Task<ImportRequest> ReadBodyAsync(HttpContext http)
    {
        if (http.Request.ContentLength > MaxBodyBytes) throw ApiProblem.BadInput("The request body is too large.");
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes) throw ApiProblem.BadInput("The request body is too large.");
            buffer.Write(chunk, 0, read);
        }
        try
        {
            return JsonSerializer.Deserialize<ImportRequest>(buffer.ToArray(), BodyOptions) ?? throw ApiProblem.BadInput("A request body is required.");
        }
        catch (JsonException)
        {
            throw ApiProblem.BadInput("The request body could not be read.");
        }
    }
}

/// <summary>
/// Fetch, plan, preview and apply (SPEC 4.11). The token is checked before any request is made, used for this call's two
/// reads, and dropped: never stored, logged, returned or put in a URL. The plan id must be a UUID that the token's own plan
/// list has, and the plan that comes back must carry it. The snapshot is read only after the fetch.
/// </summary>
public sealed partial class YnabImportService(YnabClient client, ImportSnapshotLoader snapshots, ImportWriter writer)
{
    public const string BadToken = "That is not a YNAB personal access token. Paste the token exactly as YNAB shows it.";
    public const string BadPlanId = "Choose one of your budgets in YNAB from the list.";
    public const string PlanNotListed = "That budget is not one this token can read in YNAB.";
    public const string PlanMismatch = "YNAB answered with a different budget from the one asked for. Nothing was imported.";
    public const string HashRequired = "Preview the import first: planHash is required.";
    public const string PlanChanged = "YNAB or this budget changed since the preview. Nothing was imported; read the new preview and apply again.";

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,200}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TokenShape();

    public static string CheckToken(string? token)
    {
        var trimmed = token?.Trim();
        return trimmed is not null && TokenShape().IsMatch(trimmed) ? trimmed : throw ApiProblem.BadInput(BadToken);
    }

    /// <summary>The plans this token can read whose id has the shape of a UUID; any other id is left out.</summary>
    public async Task<List<ImportPlanChoice>> PlansAsync(ImportRequest request, CancellationToken ct)
    {
        var token = CheckToken(request.Token);
        var plans = await client.PlansAsync(token, ct);
        return plans
            .Where(p => Guid.TryParseExact(p.Id, "D", out _))
            .Select(p => new ImportPlanChoice(p.Id!, (p.Name ?? "").Trim() is { Length: > 0 } name ? name[..Math.Min(name.Length, 200)] : p.Id!,
                Month(p.FirstMonth), Month(p.LastMonth)))
            .ToList();
    }

    /// <summary>A month from the source's list, echoed only when it is a date the app accepts; anything else is null.</summary>
    private static string? Month(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
        && date >= DateBounds.Min && date <= DateBounds.Max
            ? date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            : null;

    public async Task<ImportReport> PreviewAsync(ImportRequest request, CancellationToken ct) =>
        ImportReport.From(await PlanAsync(request, ct), applied: false);

    public async Task<IResult> ApplyAsync(ImportRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PlanHash)) throw ApiProblem.BadInput(HashRequired);
        var plan = await PlanAsync(request, ct);
        if (!string.Equals(plan.PlanHash, request.PlanHash.Trim(), StringComparison.Ordinal))
            return Results.Problem(title: "Not allowed", detail: PlanChanged, statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["code"] = "plan-changed", ["report"] = ImportReport.From(plan, applied: false) });
        await writer.ApplyAsync(plan, ct);
        return Results.Ok(ImportReport.From(plan, applied: true));
    }

    private async Task<ImportPlan> PlanAsync(ImportRequest request, CancellationToken ct)
    {
        var token = CheckToken(request.Token);
        var planId = request.PlanId?.Trim();
        if (!Guid.TryParseExact(planId, "D", out var planGuid)) throw ApiProblem.BadInput(BadPlanId);
        // Choices are checked for shape before any request; whether the report offers them is judged once the plan is made.
        var choices = (request.PaymentCategories ?? []).Select(c =>
            c is { } ok && ImportPlanner.IsValidId(ok.AccountId) && ImportPlanner.IsValidId(ok.CategoryId) ? ok : throw ApiProblem.BadInput(ImportPlanner.ChoiceRefused, ImportPlanner.ChoiceRefusedCode)).ToList();

        var listed = await client.PlansAsync(token, ct);
        var match = listed.FirstOrDefault(p => string.Equals(p.Id, planId, StringComparison.Ordinal)) ?? throw ApiProblem.BadInput(PlanNotListed);
        var export = await client.PlanAsync(token, planGuid, ct);
        if (!string.Equals(export.Id, match.Id, StringComparison.Ordinal)) throw ApiProblem.Conflict(PlanMismatch);

        var snapshot = await snapshots.LoadAsync(ct);
        return ImportPlanner.Plan(export, snapshot, new ImportOptions(request.ReplaceAllocations == true, choices));
    }
}
