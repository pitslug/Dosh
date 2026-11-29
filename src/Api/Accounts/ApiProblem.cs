using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Accounts;

/// <summary>
/// A request the API refuses, thrown from a service and turned into RFC 7807 problem details by
/// <see cref="ApiErrorFilter"/>. Keeps the rules in services and the endpoint handlers thin.
/// Shared by every feature in this package; it would sit better in Infrastructure.
/// </summary>
public sealed class ApiProblem : Exception
{
    private ApiProblem(int status, string title, string detail) : base(detail)
    {
        Status = status;
        Title = title;
    }

    public int Status { get; }
    public string Title { get; }

    /// <summary>400: the request itself is malformed or incomplete.</summary>
    public static ApiProblem BadInput(string detail) => new(StatusCodes.Status400BadRequest, "Invalid request", detail);

    /// <summary>404: the id in the path does not exist.</summary>
    public static ApiProblem NotFound(string detail) => new(StatusCodes.Status404NotFound, "Not found", detail);

    /// <summary>409: the request is well formed but breaks a rule, such as changing a reconciled transaction.</summary>
    public static ApiProblem Conflict(string detail) => new(StatusCodes.Status409Conflict, "Not allowed", detail);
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
            return Results.Problem(title: problem.Title, detail: problem.Message, statusCode: problem.Status);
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
