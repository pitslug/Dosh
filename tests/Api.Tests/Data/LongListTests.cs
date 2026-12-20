using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Data;

/// <summary>
/// A list of ids reaches the database as one value, never one parameter for each: sqlite takes at most 32,766 parameters, and
/// an import that changes years of rows names them all in one query (docs/SPEC.md 4.33).
/// </summary>
public class LongListTests
{
    [Fact]
    public async Task Sqlite_reads_by_a_list_longer_than_its_limit_on_parameters()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var ids = Enumerable.Range(0, 40_000).Select(_ => Guid.NewGuid()).ToList();

        Assert.Empty(await db.Set<Transaction>().Where(t => ids.Contains(t.Id)).ToListAsync());
    }

    [Fact]
    public void Postgres_is_sent_a_list_as_one_array()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=unused;Database=unused").Options);
        var ids = new List<Guid> { Guid.NewGuid(), Guid.NewGuid() };

        Assert.Contains("= ANY (@", db.Set<Transaction>().Where(t => ids.Contains(t.Id)).ToQueryString(), StringComparison.Ordinal);
    }
}
