using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Infrastructure;

/// <summary>
/// A request the API refuses, thrown from a service and turned into RFC 7807 problem details by
/// <see cref="ApiErrorFilter"/>. Keeps the rules in services and the endpoint handlers thin.
/// </summary>
public sealed class ApiProblem : Exception
{
    private ApiProblem(int status, string title, string detail, string? code = null) : base(detail)
    {
        Status = status;
        Title = title;
        Code = code;
    }

    public int Status { get; }
    public string Title { get; }

    /// <summary>A fixed machine-readable code, sent as <c>code</c> in the problem body, or null.</summary>
    public string? Code { get; }

    /// <summary>The code and words of a sqlite lock wait that ran out (docs/SPEC.md 4.33, "Several connections at once").</summary>
    public const string DatabaseBusyCode = "database_busy";

    public const string DatabaseBusyDetail = "Another change is being saved. Try again in a moment.";

    /// <summary>409 <c>database_busy</c>: another connection held the database's write lock past the wait.</summary>
    public static ApiProblem DatabaseBusy() => Conflict(DatabaseBusyDetail, DatabaseBusyCode);

    /// <summary>
    /// 404: the current budget is gone (deleted after the request passed <c>BudgetAccessFilter</c>). The same body the
    /// filter sends, so the client treats it the same way.
    /// </summary>
    public static ApiProblem BudgetNotFound() => new(StatusCodes.Status404NotFound, Budgets.BudgetAccessFilter.NotFoundTitle,
        Budgets.BudgetAccessFilter.NotFoundDetail, Budgets.BudgetAccessFilter.NotFoundCode);

    /// <summary>400: the request itself is malformed or incomplete.</summary>
    public static ApiProblem BadInput(string detail) => new(StatusCodes.Status400BadRequest, "Invalid request", detail);

    /// <summary>400 with a fixed code the client acts on.</summary>
    public static ApiProblem BadInput(string detail, string code) => new(StatusCodes.Status400BadRequest, "Invalid request", detail, code);

    /// <summary>403: the person may not do this, for a rule judged inside a service (an endpoint filter answers most).</summary>
    public static ApiProblem Forbidden(string detail) => new(StatusCodes.Status403Forbidden, "Forbidden", detail);

    /// <summary>404: the id in the path does not exist.</summary>
    public static ApiProblem NotFound(string detail) => new(StatusCodes.Status404NotFound, "Not found", detail);

    /// <summary>404 with a fixed code the client acts on.</summary>
    public static ApiProblem NotFound(string detail, string code) => new(StatusCodes.Status404NotFound, "Not found", detail, code);

    /// <summary>409: the request is well formed but breaks a rule, such as changing a reconciled transaction.</summary>
    public static ApiProblem Conflict(string detail) => new(StatusCodes.Status409Conflict, "Not allowed", detail);

    /// <summary>409 with a fixed code, for a refusal the client tells apart from others.</summary>
    public static ApiProblem Conflict(string detail, string code) => new(StatusCodes.Status409Conflict, "Not allowed", detail, code);

    /// <summary>502: a service this request depends on could not be reached or gave an answer that cannot be used.</summary>
    public static ApiProblem BadGateway(string detail) => new(StatusCodes.Status502BadGateway, "Not available", detail);

    /// <summary>502 with a fixed code, for a failure the client tells apart from others.</summary>
    public static ApiProblem BadGateway(string detail, string code) => new(StatusCodes.Status502BadGateway, "Not available", detail, code);

    /// <summary>503: a service this request depends on asks to be tried later.</summary>
    public static ApiProblem Unavailable(string detail) => new(StatusCodes.Status503ServiceUnavailable, "Not available", detail);
}

/// <summary>Turns <see cref="ApiProblem"/> and database clashes into problem details.</summary>
public sealed class ApiErrorFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (ApiProblem problem)
        {
            return ResultOf(problem);
        }
        catch (Exception e) when (Budget.BudgetService.IsDatabaseBusy(e))
        {
            // A sqlite lock wait that ran out, bare or wrapped by a save: a clash, never a 500 (docs/SPEC.md 4.33).
            return ResultOf(ApiProblem.DatabaseBusy());
        }
        catch (DbUpdateException)
        {
            // A unique index caught a clash the checks could not see, for example two imports of the same
            // batch at the same moment. Nothing was saved.
            return Results.Problem(
                title: "Not allowed",
                detail: "This change clashed with another change saved at the same time. Nothing was saved; try again.",
                statusCode: StatusCodes.Status409Conflict);
        }
    }

    private static IResult ResultOf(ApiProblem problem) =>
        problem.Code is null
            ? Results.Problem(title: problem.Title, detail: problem.Message, statusCode: problem.Status)
            : Results.Problem(title: problem.Title, detail: problem.Message, statusCode: problem.Status,
                extensions: new Dictionary<string, object?> { ["code"] = problem.Code });
}

/// <summary>Formats cents for messages, for example -$1,234.50. Integer arithmetic only.</summary>
public static class CentsText
{
    public static string Format(long cents)
    {
        var sign = cents < 0 ? "-" : "";
        // long.MinValue has no positive counterpart; it is never a real balance, so clamp it.
        var abs = cents < 0 ? -Math.Max(cents, long.MinValue + 1) : cents;
        return $"{sign}${(abs / 100).ToString("N0", System.Globalization.CultureInfo.InvariantCulture)}.{abs % 100:00}";
    }
}
