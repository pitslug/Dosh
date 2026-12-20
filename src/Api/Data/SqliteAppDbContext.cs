using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Budgeting.Api.Data;

/// <summary>
/// The context type on sqlite (docs/SPEC.md 4.33): the same sets and configuration as <see cref="AppDbContext"/>, bound to
/// its own migration set in Data/Migrations/Sqlite. Every feature injects <see cref="AppDbContext"/>.
/// </summary>
public sealed class SqliteAppDbContext : AppDbContext
{
    public SqliteAppDbContext(DbContextOptions<SqliteAppDbContext> options, CurrentBudget currentBudget)
        : base(options, currentBudget) { }

    /// <summary>For design-time tools and model tests only.</summary>
    public SqliteAppDbContext(DbContextOptions<SqliteAppDbContext> options) : base(options, null) { }

    /// <summary>
    /// A list in a query is one parameter (a JSON array), not one for each item, EF Core 10's default: sqlite takes at most
    /// 32,766, and an import names every row it changes in one query (docs/SPEC.md 4.33). Set here so no set-up can miss it.
    /// Npgsql sends a list as one array already.
    /// </summary>
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        base.OnConfiguring(optionsBuilder);
        new SqliteDbContextOptionsBuilder(optionsBuilder).UseParameterizedCollectionMode(ParameterTranslationMode.Parameter);
    }
}
