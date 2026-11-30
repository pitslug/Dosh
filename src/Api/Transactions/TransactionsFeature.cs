using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.Transactions;

public sealed class TransactionsFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<TransactionWriter>();
        services.AddScoped<TransactionQueries>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("").AddEndpointFilter<ApiErrorFilter>();

        group.MapGet("/accounts/{id:guid}/transactions",
            (Guid id, string? from, string? to, bool? includeReconciled, TransactionQueries queries) =>
                queries.ListAsync(id, from, to, includeReconciled));

        group.MapPost("/transactions", async (CreateTransactionInput input, TransactionWriter writer, TransactionQueries queries) =>
            await queries.GetAsync(await writer.CreateAsync(input)));

        group.MapPatch("/transactions/{id:guid}", async (Guid id, HttpRequest request, TransactionWriter writer, TransactionQueries queries) =>
        {
            await writer.UpdateAsync(id, await PatchBody.ReadAsync<PatchTransactionInput>(request));
            return await queries.GetAsync(id);
        });

        group.MapDelete("/transactions/{id:guid}", async (Guid id, TransactionWriter writer) =>
        {
            await writer.DeleteAsync(id);
            return Results.NoContent();
        });

        group.MapPost("/transactions/bulk", (BulkInput input, TransactionWriter writer) => writer.BulkAsync(input));
    }
}
