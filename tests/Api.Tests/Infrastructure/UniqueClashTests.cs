using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Budgeting.Api.Tests.Infrastructure;

/// <summary>
/// Which unique index refused a save, recognised the same way on both databases: Postgres names the index (SQLSTATE 23505),
/// sqlite names the columns in its message (extended code 2067, or 1555 for a primary key), anywhere in the chain of inner
/// exceptions EF Core and the provider wrap it in.
/// </summary>
public class UniqueClashTests
{
    private static readonly UniqueIndex Grant = UniqueIndex.Named("IX_BankConnections_BudgetId_GrantId", "BankConnections.BudgetId, BankConnections.GrantId");

    private static PostgresException Postgres(string sqlState, string? constraint) => new("refused", "ERROR", "ERROR", sqlState, constraintName: constraint);

    private static SqliteException Sqlite(string message, int extended) => new(message, 19, extended);

    private static DbUpdateException Wrapped(Exception inner) => new("save failed", new InvalidOperationException("provider", inner));

    [Fact]
    public void A_named_index_is_recognised_on_postgres_by_its_name()
    {
        Assert.True(UniqueClash.On(Wrapped(Postgres("23505", "IX_BankConnections_BudgetId_GrantId")), Grant));
        Assert.False(UniqueClash.On(Wrapped(Postgres("23505", "IX_BankConnections_ConsentHandle")), Grant));
        Assert.False(UniqueClash.On(Wrapped(Postgres("23505", null)), Grant));
        // Another SQLSTATE with the same name is not a unique violation.
        Assert.False(UniqueClash.On(Wrapped(Postgres("23503", "IX_BankConnections_BudgetId_GrantId")), Grant));
    }

    [Fact]
    public void A_named_index_is_recognised_on_sqlite_by_its_columns()
    {
        Assert.True(UniqueClash.On(Wrapped(Sqlite("UNIQUE constraint failed: BankConnections.BudgetId, BankConnections.GrantId", 2067)), Grant));
        Assert.False(UniqueClash.On(Wrapped(Sqlite("UNIQUE constraint failed: BankConnections.ConsentHandle", 2067)), Grant));
        // A primary key's refusal (1555) is not a named index's.
        Assert.False(UniqueClash.On(Wrapped(Sqlite("UNIQUE constraint failed: BankConnections.BudgetId, BankConnections.GrantId", 1555)), Grant));
    }

    [Fact]
    public void A_primary_key_is_recognised_by_its_name_on_postgres_and_code_1555_on_sqlite()
    {
        var key = UniqueIndex.PrimaryKey("PK_AssistantMarks", "AssistantMarks.");
        Assert.True(UniqueClash.On(Wrapped(Postgres("23505", "PK_AssistantMarks")), key));
        Assert.True(UniqueClash.On(Wrapped(Sqlite("UNIQUE constraint failed: AssistantMarks.TransactionId", 1555)), key));
        Assert.False(UniqueClash.On(Wrapped(Sqlite("UNIQUE constraint failed: AssistantMarks.TransactionId", 2067)), key));
    }

    [Fact]
    public void Any_index_on_a_table_is_recognised_by_the_name_prefix_and_the_table_in_the_message()
    {
        var links = UniqueIndex.AnyOn("BankLinks");
        Assert.True(UniqueClash.On(Wrapped(Postgres("23505", "IX_BankLinks_AccountId")), links));
        Assert.True(UniqueClash.On(Wrapped(Postgres("23505", "IX_BankLinks_BudgetId_BankAccountId")), links));
        Assert.False(UniqueClash.On(Wrapped(Postgres("23505", "PK_BankLinks")), links));
        Assert.False(UniqueClash.On(Wrapped(Postgres("23505", null)), links));
        Assert.True(UniqueClash.On(Wrapped(Sqlite("UNIQUE constraint failed: BankLinks.AccountId", 2067)), links));
        Assert.False(UniqueClash.On(Wrapped(Sqlite("UNIQUE constraint failed: BankConnections.GrantId", 2067)), links));
    }

    [Fact]
    public void Any_of_several_indexes_is_recognised_and_nothing_else()
    {
        var two = new[] { UniqueIndex.Named("IX_ScheduledItems_CategoryId", "ScheduledItems.CategoryId"), UniqueIndex.Named("IX_Needs_CategoryId", "Needs.CategoryId") };
        Assert.True(UniqueClash.On(Wrapped(Postgres("23505", "IX_Needs_CategoryId")), two));
        Assert.True(UniqueClash.On(Wrapped(Sqlite("UNIQUE constraint failed: ScheduledItems.CategoryId", 2067)), two));
        Assert.False(UniqueClash.On(Wrapped(Postgres("23505", "IX_Settings_Key")), two));
        Assert.False(UniqueClash.On(Wrapped(Postgres("23505", "IX_Needs_CategoryId")))); // no index named, none recognised
    }

    [Fact]
    public void The_exception_itself_counts_as_well_as_any_it_wraps()
    {
        Assert.True(UniqueClash.On(Postgres("23505", "IX_BankConnections_BudgetId_GrantId"), Grant));
        Assert.True(UniqueClash.On(Wrapped(Wrapped(Postgres("23505", "IX_BankConnections_BudgetId_GrantId"))), Grant));
        Assert.False(UniqueClash.On(null, Grant));
        Assert.False(UniqueClash.On(new InvalidOperationException("other"), Grant));
    }

    [Fact]
    public async Task A_real_refusal_by_the_database_is_recognised()
    {
        using var host = new TestHost();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var key = "unique-clash-" + Guid.NewGuid();
        db.Add(new Setting { Key = key, Value = "1" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        db.Add(new Setting { Key = key, Value = "2" });
        var refused = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.True(UniqueClash.On(refused, UniqueIndex.Named("IX_Settings_Key", "Settings.Key")));
        Assert.False(UniqueClash.On(refused, UniqueIndex.Named("IX_Budgets_NormalisedName", "Budgets.NormalisedName")));
    }
}
