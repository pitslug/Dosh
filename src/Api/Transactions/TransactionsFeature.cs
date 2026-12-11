using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Undo;

namespace Budgeting.Api.Transactions;

public sealed class TransactionsFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<TransactionWriter>();
        services.AddScoped<TransactionQueries>();
        services.AddScoped<CategoryChangeAllocations>();
        services.AddScoped<BankMatchWriter>();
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

        group.MapGet("/transactions", ([AsParameters] AllAccountsQuery query, TransactionQueries queries) => queries.AllAccountsAsync(query));

        group.MapPost("/transactions", async (CreateTransactionInput input, TransactionWriter writer, TransactionQueries queries, UndoJournal journal) =>
        {
            var id = await writer.CreateAsync(input);
            return await queries.GetAsync(id) with { UndoStepId = journal.LastStepId };
        });

        group.MapPatch("/transactions/{id:guid}", async (Guid id, HttpRequest request, TransactionWriter writer, TransactionQueries queries, UndoJournal journal) =>
        {
            var approvedNow = await writer.UpdateAsync(id, await PatchBody.ReadAsync<PatchTransactionInput>(request));
            return await queries.GetAsync(id) with { UndoStepId = journal.LastStepId, ApprovedNow = approvedNow, AllocationsStayed = writer.AllocationsStayed, AllocationMoves = writer.AllocationMoves, RuleMade = writer.RuleMade, PaymentLearned = writer.PaymentLearned };
        });

        group.MapDelete("/transactions/{id:guid}", async (Guid id, bool? unlock, TransactionWriter writer, UndoJournal journal) =>
        {
            await writer.DeleteAsync(id, unlock == true);
            return new UndoStepAnswer(journal.LastStepId);
        });

        group.MapPost("/transactions/bulk", (BulkInput input, TransactionWriter writer) => writer.BulkAsync(input));

        // Matching bank rows with typed ones by hand (docs/SPEC.md 4.19): each answers the typed row as it now stands.
        group.MapPost("/transactions/merge", async (MergeInput input, BankMatchWriter writer, TransactionQueries queries, UndoJournal journal) =>
        {
            var id = await writer.MergeAsync(input);
            return await queries.GetAsync(id) with { UndoStepId = journal.LastStepId };
        });
        group.MapPost("/transactions/{id:guid}/unmatch", async (Guid id, BankMatchWriter writer, TransactionQueries queries, UndoJournal journal, CancellationToken ct) =>
        {
            await writer.UnmatchAsync(id, ct);
            return await queries.GetAsync(id) with { UndoStepId = journal.LastStepId };
        });

        // What a category change would move of past months' allocations (docs/SPEC.md 4.4, "Moving the allocations too"): the
        // write's own code with nothing saved, so the question shows the server's figures.
        group.MapPost("/transactions/{id:guid}/allocation-moves", async (Guid id, HttpRequest request, TransactionWriter writer) =>
            await writer.PreviewUpdateAsync(id, await PatchBody.ReadAsync<PatchTransactionInput>(request)));
        group.MapPost("/transactions/bulk/allocation-moves", (BulkInput input, TransactionWriter writer) => writer.PreviewBulkAsync(input));
    }
}
