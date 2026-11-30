using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Ingest;

public sealed record IngestRow(string? ImportId, DateOnly? Date, long? AmountCents, string? PayeeName, string? Memo);

public sealed record IngestBatch(string? Source, List<IngestRow>? Transactions);

public enum IngestStatus { Created, Duplicate, PreviouslyDeleted }

public sealed record IngestRowResult(string ImportId, IngestStatus Status, Guid? TransactionId);

public sealed record IngestResult(int Created, int Duplicates, IReadOnlyList<IngestRowResult> Results);

public sealed class IngestFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddScoped<Ingester>();

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("/ingest").AddEndpointFilter<ApiErrorFilter>();
        group.MapPost("/accounts/{id:guid}/transactions", (Guid id, IngestBatch batch, Ingester ingester) => ingester.IngestAsync(id, batch));
    }
}

/// <summary>
/// The one way transactions arrive from outside the UI. Idempotent on (account, importId); an import id the
/// user deleted is never created again; a batch is saved with one SaveChanges, so all of it lands or none.
/// </summary>
public sealed class Ingester(AppDbContext db, PayeeDirectory payees, OccurrenceMatcher matcher)
{
    public async Task<IngestResult> IngestAsync(Guid accountId, IngestBatch batch)
    {
        var account = await db.Set<Account>().FindAsync(accountId) ?? throw ApiProblem.NotFound($"There is no account with id {accountId}.");
        if (account.IsClosed) throw ApiProblem.Conflict($"{account.Name} is closed. Reopen it before importing.");
        if (account.Group == AccountGroup.Tracking) throw ApiProblem.Conflict($"{account.Name} is a tracking account; it holds valuations, not transactions.");
        var rows = batch.Transactions ?? throw ApiProblem.BadInput("transactions is required.");
        RequireComplete(rows);

        var importIds = rows.Select(r => r.ImportId!).Distinct().ToList();
        var existing = await db.Set<Transaction>()
            .Where(t => t.AccountId == accountId && t.ImportId != null && importIds.Contains(t.ImportId))
            .ToDictionaryAsync(t => t.ImportId!, t => t.Id);
        var deleted = (await db.Set<ImportTombstone>()
            .Where(t => t.AccountId == accountId && importIds.Contains(t.ImportId))
            .Select(t => t.ImportId)
            .ToListAsync()).ToHashSet();

        var now = DateTimeOffset.UtcNow;
        var results = new List<IngestRowResult>();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var importId = row.ImportId!;
            if (deleted.Contains(importId))
            {
                results.Add(new IngestRowResult(importId, IngestStatus.PreviouslyDeleted, null));
            }
            else if (existing.TryGetValue(importId, out var existingId))
            {
                results.Add(new IngestRowResult(importId, IngestStatus.Duplicate, existingId));
            }
            else
            {
                var created = await CreateAsync(account, row, now.AddMicroseconds(i));
                existing[importId] = created.Id;
                results.Add(new IngestRowResult(importId, IngestStatus.Created, created.Id));
            }
        }

        await db.SaveChangesAsync();
        var createdCount = results.Count(r => r.Status == IngestStatus.Created);
        return new IngestResult(createdCount, results.Count - createdCount, results);
    }

    /// <summary>Checks every row before anything is added, so a bad row refuses the whole batch.</summary>
    private static void RequireComplete(List<IngestRow> rows)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (string.IsNullOrWhiteSpace(row.ImportId)) throw ApiProblem.BadInput($"Transaction {i + 1} has no importId. Nothing was imported.");
            if (row.Date is null) throw ApiProblem.BadInput($"Transaction {i + 1} ({row.ImportId}) has no date. Nothing was imported.");
            if (row.AmountCents is null) throw ApiProblem.BadInput($"Transaction {i + 1} ({row.ImportId}) has no amountCents. Nothing was imported.");
            DateBounds.Check(row.Date.Value, $"Transaction {i + 1}'s date");
            FieldLimits.Check(row.ImportId, FieldLimits.ImportId, $"Transaction {i + 1}'s importId");
            FieldLimits.Check(row.PayeeName?.Trim(), FieldLimits.Name, $"Transaction {i + 1}'s payeeName");
            FieldLimits.Check(row.Memo?.Trim(), FieldLimits.Memo, $"Transaction {i + 1}'s memo");
        }
    }

    /// <summary>
    /// The payee's last category is offered only if it is still a leaf and suits the account: a payment
    /// category never lands on card spending.
    /// </summary>
    private async Task<bool> LastCategoryFitsAsync(Guid categoryId, Account account) =>
        await db.Set<Category>().FindAsync(categoryId) is Category category
        && CategoryRules.CanBeUsedOn(category, account.Group)
        && !await CategoryRules.HasItemsAsync(db, categoryId);

    /// <summary>
    /// An imported row waits for approval, uncleared, with the payee's last category if it has one.
    /// <paramref name="createdAt"/> steps by a microsecond per row so rows on one day keep the batch order.
    /// </summary>
    private async Task<Transaction> CreateAsync(Account account, IngestRow row, DateTimeOffset createdAt)
    {
        Payee? payee = string.IsNullOrWhiteSpace(row.PayeeName) ? null : await payees.FindOrCreateAsync(row.PayeeName);
        Guid? categoryId = null;
        if (payee?.LastCategoryId is Guid last && await LastCategoryFitsAsync(last, account)) categoryId = last;

        var transaction = new Transaction
        {
            AccountId = account.Id,
            Date = row.Date!.Value,
            AmountCents = row.AmountCents!.Value,
            PayeeId = payee?.Id,
            CategoryId = categoryId,
            Memo = row.Memo?.Trim() ?? "",
            State = TransactionState.Uncleared,
            NeedsApproval = true,
            ImportId = row.ImportId,
            CreatedAt = createdAt,
        };
        db.Add(transaction);
        await matcher.MatchAsync(transaction);
        return transaction;
    }
}
