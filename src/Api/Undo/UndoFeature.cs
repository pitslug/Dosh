using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.Undo;

/// <summary>
/// Undo and redo (docs/SPEC.md 4.14): <c>POST /undo-steps/{id}/undo</c> and <c>/redo</c> under the budget prefix, for any
/// member of the budget, with no body. The id has no route constraint, so a malformed id reaches the handler and answers
/// as an unknown step does.
/// </summary>
public sealed class UndoFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<UndoJournal>();
        services.AddScoped<UndoService>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("").AddEndpointFilter<ApiErrorFilter>();
        group.MapPost("/undo-steps/{id}/undo", (string id, UndoService undo) => undo.UndoAsync(id));
        group.MapPost("/undo-steps/{id}/redo", (string id, UndoService undo) => undo.RedoAsync(id));
    }
}
