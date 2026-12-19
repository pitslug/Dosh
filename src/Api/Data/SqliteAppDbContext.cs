using Microsoft.EntityFrameworkCore;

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
}
