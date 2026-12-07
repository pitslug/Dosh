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

        group.MapPost("/{id:guid}/reconcile", (Guid id, ReconcileInput input, Reconciler reconciler) =>
            reconciler.ReconcileAsync(id, input));
    }
}
