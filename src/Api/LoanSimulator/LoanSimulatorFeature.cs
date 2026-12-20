using Budgeting.Api.Budgets;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.LoanSimulator;

/// <summary>
/// The loan simulator (docs/SPEC.md 4.27): a projection that reads the budget's loans (and whether a linked property account exists) and writes only saved scenarios; no
/// budget figure reads either. No handler binds <c>budgetId</c>: the budget is the request's <c>CurrentBudget</c>.
/// </summary>
public sealed class LoanSimulatorFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<LoanSimulatorStart>();
        services.AddScoped<LoanScenarioService>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        // A run writes nothing and reads only whether a linked property account exists (in Advanced, never its value); it runs
        // in the budget so that it answers only to a member and the account is found through the budget filter.
        // So someone who can only view the budget may use it too (docs/SPEC.md 4.39).
        budget.MapGroup("/loan-simulator").AddEndpointFilter<ApiErrorFilter>()
            .MapPost("/run", (SimulationInputsBody inputs, AppDbContext db) => inputs.RunAsync(db)).OpenToViewers();
        budget.MapGroup("/accounts").AddEndpointFilter<ApiErrorFilter>()
            .MapGet("/{id:guid}/loan-simulator/start", (Guid id, LoanSimulatorStart start) => start.FromLoanAsync(id));

        var scenarios = budget.MapGroup("/loan-scenarios").AddEndpointFilter<ApiErrorFilter>();
        scenarios.MapGet("", (LoanScenarioService service) => service.ListAsync());
        scenarios.MapGet("/{id:guid}", (Guid id, LoanScenarioService service) => service.GetAsync(id));
        scenarios.MapPost("", (CreateLoanScenarioInput input, LoanScenarioService service) => service.CreateAsync(input));
        scenarios.MapPut("/{id:guid}", (Guid id, ReplaceLoanScenarioInput input, LoanScenarioService service) => service.ReplaceAsync(id, input));
        scenarios.MapDelete("/{id:guid}", async (Guid id, LoanScenarioService service) =>
        {
            await service.DeleteAsync(id);
            return Results.NoContent();
        });
    }
}
