using Budgeting.Api.BankFeed;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.Assistant;

/// <summary>
/// The AI assistant (docs/SPEC.md 4.40): a key an administrator makes for one budget, and <c>/mcp</c>, where an assistant that
/// holds it reads that budget and can change nothing, unless the key may categorise and approve what waits (4.42). <c>/mcp</c> is the one place budget data is read outside
/// <c>/api/budgets/{budgetId}</c>.
/// </summary>
public sealed class AssistantFeature : IFeature
{
    public const string WellKnownPath = "/.well-known/{**rest}";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<AssistantRate>();
        services.AddScoped<AssistantTools>();
        services.AddScoped<AssistantChangeWriter>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        AssistantEndpoints.Map(budget);
        AssistantChecked.Map(budget);
    }

    public void MapPublicEndpoints(IEndpointRouteBuilder root)
    {
        // Every method, so nothing falls through to the web client.
        root.Map(McpEndpoint.Path, McpEndpoint.HandleAsync).AllowAnonymous().WithBodyLimit(McpEndpoint.MaxBodyBytes);
        // An assistant refused with a 401 may look here for an OAuth server; there is none, and the web client's page is no answer.
        root.MapMethods(WellKnownPath, [HttpMethods.Get, HttpMethods.Head],
            http => BankFeedPublicEndpoints.NotFoundAsync(http, "There is nothing here.")).AllowAnonymous();
    }
}
