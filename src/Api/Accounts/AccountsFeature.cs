using Budgeting.Api.Infrastructure;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Budgeting.Api.Accounts;

public sealed class AccountsFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<AccountService>();
        services.AddScoped<Reconciler>();
        services.AddHostedService<BalancingStartup>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("/accounts").AddEndpointFilter<ApiErrorFilter>();

        group.MapGet("", (AccountService accounts) => accounts.ListAsync());

        group.MapPost("", async (CreateAccountInput input, AccountService accounts, CancellationToken ct) =>
            await accounts.GetAsync(await accounts.CreateAsync(input, ct)));

        // The order of one group's open accounts, saved whole (docs/SPEC.md 4.32).
        group.MapPut("/order", async (AccountOrderInput input, AccountService accounts) =>
        {
            await accounts.OrderAsync(input);
            return Results.NoContent();
        });

        group.MapPatch("/{id:guid}", async (Guid id, UpdateAccountInput input, AccountService accounts) =>
        {
            await accounts.UpdateAsync(id, input);
            return await accounts.GetAsync(id);
        });

        group.MapPost("/{id:guid}/close", async (Guid id, AccountService accounts) =>
        {
            await accounts.CloseAsync(id);
            return await accounts.GetAsync(id);
        });

        group.MapPost("/{id:guid}/reopen", async (Guid id, AccountService accounts) =>
        {
            await accounts.ReopenAsync(id);
            return await accounts.GetAsync(id);
        });

        group.MapGet("/{id:guid}/loan-rates", (Guid id, AccountService accounts) => accounts.RatesAsync(id));

        group.MapPost("/{id:guid}/loan-rates", (Guid id, LoanRateInput input, AccountService accounts) => accounts.SetRateAsync(id, input));

        group.MapDelete("/{id:guid}/loan-rates/{rateId:guid}", (Guid id, Guid rateId, AccountService accounts) => accounts.RemoveRateAsync(id, rateId));

        group.MapPost("/{id:guid}/reconcile", (Guid id, ReconcileInput input, Reconciler reconciler) =>
            reconciler.ReconcileAsync(id, input));
    }
}
