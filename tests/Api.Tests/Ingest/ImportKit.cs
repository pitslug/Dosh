using Budgeting.Api.Data;
using Budgeting.Api.Ingest;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Ingest;

/// <summary>Calls the importer-only methods directly, as the importer will, in one request-like scope. All data is invented.</summary>
public static class ImportKit
{
    /// <summary>Runs <paramref name="action"/> in a fresh scope working in the budget (the default one if omitted).</summary>
    public static async Task InScopeAsync(IServiceProvider services, Func<IServiceProvider, AppDbContext, Task> action, Guid? budgetId = null)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(budgetId ?? TestHost.DefaultBudgetId);
        await action(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// <summary>Adds one imported row (or pair) through <see cref="IngestService"/> and saves, as the importer's writer will.</summary>
    public static async Task<ImportedIngestResult> AddAsync(IServiceProvider services, ImportedRow row, bool skipPayeeLastCategory = true, Guid? budgetId = null)
    {
        ImportedIngestResult? result = null;
        await InScopeAsync(services, async (sp, db) =>
        {
            result = await sp.GetRequiredService<IngestService>().AddImportedAsync(row, DateTimeOffset.UtcNow, skipPayeeLastCategory);
            await db.SaveChangesAsync();
        }, budgetId);
        return result!;
    }

    public static ImportedRow Plain(Guid accountId, string importId, long amountCents = -2500, Guid? categoryId = null,
        TransactionState state = TransactionState.Uncleared, bool needsApproval = true, string? payeeName = "Corner Store", string memo = "",
        string date = "2026-11-10") =>
        new(accountId, importId, DateOnly.ParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), amountCents, payeeName, categoryId, false, memo, state, needsApproval);

    public static ImportedRow Transfer(Guid accountId, string importId, Guid otherAccountId, string otherImportId, long amountCents = -10000,
        Guid? categoryId = null, TransactionState state = TransactionState.Cleared, TransactionState otherState = TransactionState.Uncleared,
        string memo = "", string otherMemo = "", bool otherNeedsApproval = true, string date = "2026-11-10") =>
        new(accountId, importId, DateOnly.ParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), amountCents, null, categoryId, false, memo, state, false,
            Transfer: new ImportedTransferSide(otherAccountId, otherImportId, otherState, otherNeedsApproval, otherMemo));

    public static Task<List<Transaction>> RowsAsync(AppDbContext db, Guid accountId) =>
        db.Set<Transaction>().AsNoTracking().Where(t => t.AccountId == accountId).ToListAsync();

    public static Task<List<ImportTombstone>> TombstonesAsync(AppDbContext db, Guid accountId) =>
        db.Set<ImportTombstone>().AsNoTracking().Where(t => t.AccountId == accountId).ToListAsync();
}

/// <summary>Counts the saves that write transactions, to show a write path saves once.</summary>
public sealed class TransactionSaveCounter : SaveChangesInterceptor
{
    public int Count { get; set; }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context
            && context.ChangeTracker.Entries<Transaction>().Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
            Count++;
        return ValueTask.FromResult(result);
    }
}

/// <summary>Runs <see cref="Race"/> once, the first time a save matches <see cref="When"/>, before that save reaches the database.</summary>
public sealed class RaceBeforeSave : SaveChangesInterceptor
{
    public Func<DbContext, bool> When { get; set; } = _ => false;
    public Func<Task>? Race { get; set; }
    public bool Ran { get; private set; }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (!Ran && Race is not null && eventData.Context is { } context && When(context))
        {
            Ran = true;
            await Race();
        }
        return result;
    }
}
