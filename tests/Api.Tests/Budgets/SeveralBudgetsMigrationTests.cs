using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Budgeting.Api.Tests.Budgets;

/// <summary>A test that needs a real Postgres server: skipped unless TEST_POSTGRES holds a connection string (CI).</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TEST_POSTGRES")))
            Skip = "Needs Postgres: set TEST_POSTGRES to a connection string. Runs in CI.";
    }
}

/// <summary>
/// A test of the default test host's own sqlite database: skipped when TEST_POSTGRES is set, because the host is then
/// on Postgres (AGENTS: a test that describes the test host's database is right on both providers).
/// </summary>
public sealed class SqliteHostFactAttribute : FactAttribute
{
    public SqliteHostFactAttribute()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TEST_POSTGRES")))
            Skip = "The test host is on Postgres here; this test is about its sqlite database.";
    }
}

/// <summary>
/// The hand-edited <c>SeveralBudgets</c> migration (docs/SPEC.md 4.10). Only Postgres runs migrations, so these run
/// only where TEST_POSTGRES is set. All rows are synthetic.
/// </summary>
public class SeveralBudgetsMigrationTests
{
    private static readonly string[] BudgetDataTables =
    [
        "Accounts", "LoanTerms", "LoanRates", "Valuations", "Reconciliations", "CategoryGroups", "Categories",
        "Allocations", "Needs", "Payees", "PayeeNames", "ScheduledItems", "Transactions", "ImportTombstones", "UndoSteps", "AllocationChanges", "CategoryAliases",
        "BankConnections", "BankLinks", "BankFeedStarts", "PayeeRules", "BankMatches", "LoanScenarios", "FileImportColumns", "AssistantMarks", "NeedSnoozes",
    ];

    internal sealed class ThrowawayDatabase : IAsyncDisposable
    {
        private readonly string _server = Environment.GetEnvironmentVariable("TEST_POSTGRES")!;
        private readonly string _name = "m_" + Guid.NewGuid().ToString("N");

        public string ConnectionString => new NpgsqlConnectionStringBuilder(_server) { Database = _name, Pooling = false }.ConnectionString;

        public async Task CreateAsync() => await AdminAsync($"CREATE DATABASE \"{_name}\"");

        public AppDbContext Context() => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(ConnectionString).Options);

        public async Task MigrateAsync(string? target = null)
        {
            await using var db = Context();
            await db.GetService<IMigrator>().MigrateAsync(target);
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        public async Task<List<object?[]>> QueryAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<object?[]>();
            while (await reader.ReadAsync())
            {
                var row = new object?[reader.FieldCount];
                for (var i = 0; i < row.Length; i++) row[i] = await reader.IsDBNullAsync(i) ? null : reader.GetValue(i);
                rows.Add(row);
            }
            return rows;
        }

        private async Task AdminAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(_server) { Database = "postgres", Pooling = false }.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync() => await AdminAsync($"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");
    }

    private static async Task AssertBudgetIdRequiredWithForeignKeyAndIndexAsync(ThrowawayDatabase db)
    {
        foreach (var table in BudgetDataTables)
        {
            var nullable = await db.QueryAsync($"""
                SELECT is_nullable FROM information_schema.columns WHERE table_name = '{table}' AND column_name = 'BudgetId'
                """);
            Assert.True(nullable.Count == 1 && (string)nullable[0][0]! == "NO", $"{table}.BudgetId should be required.");

            var foreignKeys = await db.QueryAsync($"""
                SELECT ccu.table_name FROM information_schema.table_constraints tc
                JOIN information_schema.key_column_usage kcu ON tc.constraint_name = kcu.constraint_name AND tc.table_name = kcu.table_name
                JOIN information_schema.constraint_column_usage ccu ON tc.constraint_name = ccu.constraint_name
                WHERE tc.constraint_type = 'FOREIGN KEY' AND tc.table_name = '{table}' AND kcu.column_name = 'BudgetId'
                """);
            Assert.True(foreignKeys.Any(r => (string)r[0]! == "Budgets"), $"{table}.BudgetId should reference Budgets.");

            var indexes = await db.QueryAsync($"""
                SELECT indexname FROM pg_indexes WHERE tablename = '{table}' AND indexdef LIKE '%("BudgetId"%'
                """);
            Assert.True(indexes.Count > 0, $"{table}.BudgetId should have an index.");
        }
    }

    [PostgresFact]
    public async Task Migrating_an_instance_with_data_puts_everything_in_one_budget_and_keeps_members_access()
    {
        await using var db = new ThrowawayDatabase();
        await db.CreateAsync();
        await db.MigrateAsync("SignInButtonIcon");

        Guid admin = Guid.NewGuid(), member = Guid.NewGuid(), disabled = Guid.NewGuid(), account = Guid.NewGuid(),
            group = Guid.NewGuid(), category = Guid.NewGuid(), payee = Guid.NewGuid(), transaction = Guid.NewGuid();
        await db.ExecuteAsync($"""
            INSERT INTO "Users" ("Id", "Username", "NormalisedUsername", "DisplayName", "IsAdmin", "IsDisabled", "CreatedAt", "SessionStamp") VALUES
                ('{admin}', 'admin.one', 'ADMIN.ONE', 'Admin One', TRUE, FALSE, now(), 's1'),
                ('{member}', 'member.one', 'MEMBER.ONE', 'Member One', FALSE, FALSE, now(), 's2'),
                ('{disabled}', 'member.two', 'MEMBER.TWO', 'Member Two', FALSE, TRUE, now(), 's3');
            INSERT INTO "Accounts" ("Id", "Name", "Group", "IsClosed", "SortOrder") VALUES ('{account}', 'Everyday', 'Cash', FALSE, 0);
            INSERT INTO "CategoryGroups" ("Id", "Name", "SortOrder") VALUES ('{group}', 'Living', 0);
            INSERT INTO "Categories" ("Id", "GroupId", "Name", "Kind", "Priority", "SortOrder", "IsHidden")
                VALUES ('{category}', '{group}', 'Food', 'Normal', 'Important', 0, FALSE);
            INSERT INTO "Payees" ("Id", "Name", "NormalisedName") VALUES ('{payee}', 'Corner Shop', 'CORNER SHOP');
            INSERT INTO "Transactions" ("Id", "AccountId", "Date", "AmountCents", "PayeeId", "CategoryId", "Memo", "State", "NeedsApproval",
                    "IsIncome", "IsStartingBalance", "IsBalancing", "CreatedAt")
                VALUES ('{transaction}', '{account}', '2026-11-05', -1200, '{payee}', '{category}', '', 'Cleared', FALSE, FALSE, FALSE, FALSE, now());
            INSERT INTO "Settings" ("Id", "Key", "Value") VALUES ('{Guid.NewGuid()}', 'week_count_weekday', 'tuesday');
            """);

        await db.MigrateAsync();

        var budgets = await db.QueryAsync("""SELECT "Id", "Name", "NormalisedName", "WeekCountWeekday" FROM "Budgets" """);
        var budget = Assert.Single(budgets);
        Assert.Equal(("Budget", "BUDGET", "Tuesday"), ((string)budget[1]!, (string)budget[2]!, (string)budget[3]!));
        var budgetId = (Guid)budget[0]!;
        foreach (var table in BudgetDataTables)
        {
            var wrong = await db.QueryAsync($"""SELECT count(*) FROM "{table}" WHERE "BudgetId" <> '{budgetId}' """);
            Assert.Equal(0L, (long)wrong[0][0]!);
        }
        foreach (var table in new[] { "Accounts", "CategoryGroups", "Categories", "Payees", "Transactions" })
        {
            var right = await db.QueryAsync($"""SELECT count(*) FROM "{table}" WHERE "BudgetId" = '{budgetId}' """);
            Assert.Equal(1L, (long)right[0][0]!);
        }

        var access = (await db.QueryAsync($"""SELECT "UserId" FROM "BudgetAccess" WHERE "BudgetId" = '{budgetId}' """)).Select(r => (Guid)r[0]!).ToHashSet();
        Assert.Equal(new HashSet<Guid> { member, disabled }, access);
        Assert.Empty(await db.QueryAsync("""SELECT 1 FROM "Settings" WHERE "Key" = 'week_count_weekday' """));

        // ManagingPayees (docs/SPEC.md 4.12): the payee has exactly one name row, its own, and is found by it.
        var names = await db.QueryAsync($"""SELECT "PayeeId", "Name", "NormalisedName", "BudgetId" FROM "PayeeNames" WHERE "PayeeId" = '{payee}' """);
        var name = Assert.Single(names);
        Assert.Equal((payee, "Corner Shop", "CORNER SHOP", budgetId), ((Guid)name[0]!, (string)name[1]!, (string)name[2]!, (Guid)name[3]!));
        var found = await db.QueryAsync("""
            SELECT p."Id" FROM "Payees" p JOIN "PayeeNames" n ON n."PayeeId" = p."Id" WHERE n."NormalisedName" = 'CORNER SHOP'
            """);
        Assert.Equal(payee, (Guid)Assert.Single(found)[0]!);
        Assert.Empty(await db.QueryAsync("""
            SELECT 1 FROM information_schema.columns WHERE table_name = 'Payees' AND column_name = 'NormalisedName'
            """));
        await AssertBudgetIdRequiredWithForeignKeyAndIndexAsync(db);
    }

    /// <summary>
    /// ManagingPayees' Down fills each payee's normalised name from its own name row, and refuses loudly, changing nothing,
    /// when a payee has none rather than write a guess.
    /// </summary>
    [PostgresFact]
    public async Task Undoing_managing_payees_restores_each_payees_normalised_name_and_refuses_when_one_has_no_own_name_row()
    {
        await using var db = new ThrowawayDatabase();
        await db.CreateAsync();
        await db.MigrateAsync();
        Guid budget = Guid.NewGuid(), kept = Guid.NewGuid(), orphan = Guid.NewGuid();
        await db.ExecuteAsync($"""
            INSERT INTO "Budgets" ("Id", "Name", "NormalisedName", "WeekCountWeekday", "CreatedAt") VALUES ('{budget}', 'Budget', 'BUDGET', 'Friday', now());
            INSERT INTO "Payees" ("Id", "BudgetId", "Name", "Revision") VALUES ('{kept}', '{budget}', 'Corner  Shop', 0), ('{orphan}', '{budget}', 'Lost Name', 0);
            INSERT INTO "PayeeNames" ("Id", "BudgetId", "PayeeId", "Name", "NormalisedName") VALUES
                ('{Guid.NewGuid()}', '{budget}', '{kept}', 'Corner  Shop', 'CORNER SHOP'),
                ('{Guid.NewGuid()}', '{budget}', '{kept}', 'Old Corner', 'OLD CORNER'),
                ('{Guid.NewGuid()}', '{budget}', '{orphan}', 'Something Else', 'SOMETHING ELSE');
            """);

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => db.MigrateAsync("ImportFoundations"));
        Assert.Contains("own name", refused.Message);
        Assert.Single(await db.QueryAsync("""SELECT 1 FROM information_schema.tables WHERE table_name = 'PayeeNames'"""));

        await db.ExecuteAsync($"""INSERT INTO "PayeeNames" ("Id", "BudgetId", "PayeeId", "Name", "NormalisedName") VALUES ('{Guid.NewGuid()}', '{budget}', '{orphan}', 'Lost Name', 'LOST NAME');""");
        await db.MigrateAsync("ImportFoundations");

        var restored = (await db.QueryAsync("""SELECT "Id", "NormalisedName" FROM "Payees" """)).ToDictionary(r => (Guid)r[0]!, r => (string)r[1]!);
        Assert.Equal(new Dictionary<Guid, string> { [kept] = "CORNER SHOP", [orphan] = "LOST NAME" }, restored);
    }

    [PostgresFact]
    public async Task Migrating_an_instance_never_set_up_creates_no_budget()
    {
        await using var db = new ThrowawayDatabase();
        await db.CreateAsync();
        await db.MigrateAsync();

        Assert.Empty(await db.QueryAsync("""SELECT 1 FROM "Budgets" """));
        await AssertBudgetIdRequiredWithForeignKeyAndIndexAsync(db);
    }
}
