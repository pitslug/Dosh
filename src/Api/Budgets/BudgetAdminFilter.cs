using Budgeting.Api.Auth;
using Microsoft.AspNetCore.Authorization;

namespace Budgeting.Api.Budgets;

/// <summary>
/// Lets a request about a budget on only if <see cref="AuthNames.AdminPolicy"/> passes for the signed-in user, otherwise 403 in
/// <paramref name="words"/>. An endpoint filter rather than <c>RequireAuthorization</c>, because it then runs after
/// <see cref="BudgetAccessFilter"/>: someone who may not see the budget gets the 404 of one that does not exist.
/// </summary>
internal sealed class BudgetAdminFilter(string words) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
        if (!(await authorization.AuthorizeAsync(http.User, AuthNames.AdminPolicy)).Succeeded)
            return Results.Problem(title: "Forbidden", detail: words, statusCode: StatusCodes.Status403Forbidden);
        return await next(context);
    }
}
