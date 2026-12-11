using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.LoanSimulator;

/// <summary>
/// A saved loan simulator scenario (docs/SPEC.md 4.27, "Scenarios"): budget data, the budget's and not its maker's. The
/// simulator is a projection: it reads loans and writes only these rows, and no budget figure reads them. Written only by
/// <see cref="LoanScenarioService"/>; records no undo step.
/// </summary>
public sealed class LoanScenario : IBudgetOwned, IRevisioned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }

    /// <summary>The name as shown, trimmed, 1 to <see cref="LoanScenarioConfiguration.NameLength"/> characters.</summary>
    public required string Name { get; set; }

    /// <summary><see cref="Name"/> folded to lower case (<see cref="LoanScenarioService.KeyOf"/>): unique in the budget by an index.</summary>
    public required string NameKey { get; set; }

    /// <summary>
    /// The loan the scenario started from, or null for figures typed in. The foreign key is Restrict: <c>BudgetRemoval</c>
    /// removes scenarios before accounts. Read as null once the account is no longer a loan.
    /// </summary>
    public Guid? AccountId { get; set; }

    /// <summary>The inputs as JSON text with a format number (<see cref="StoredInputs"/>).</summary>
    public required string Inputs { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>A concurrency token the save override raises on every change: a PUT writes with the revision it read.</summary>
    public int Revision { get; set; }
}

public sealed class LoanScenarioConfiguration : IEntityTypeConfiguration<LoanScenario>
{
    public const int NameLength = 80;

    /// <summary>One name per budget, case ignored (named, so the budget's own convention index is kept beside it).</summary>
    public const string NameKeyIndex = "IX_LoanScenarios_BudgetId_NameKey";

    public void Configure(EntityTypeBuilder<LoanScenario> builder)
    {
        builder.ToTable("LoanScenarios");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Name).HasMaxLength(NameLength);
        builder.Property(s => s.NameKey).HasMaxLength(NameLength);
        builder.HasIndex(s => new { s.BudgetId, s.NameKey }, NameKeyIndex).IsUnique();
        builder.HasIndex(s => s.AccountId);
        builder.Property(s => s.Revision).IsConcurrencyToken();
        builder.HasOne<Account>().WithMany().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Restrict);
    }

    /// <summary>
    /// True when the name index refused the save: another scenario took the name between the check and the save. Postgres
    /// names the index (SQLSTATE 23505); sqlite names the columns in its message. The whole chain of inner exceptions is
    /// searched, since EF Core and the provider each wrap it.
    /// </summary>
    public static bool IsNameClash(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException { SqlState: "23505" } postgres && postgres.ConstraintName == NameKeyIndex) return true;
            if (e is SqliteException { SqliteExtendedErrorCode: 2067 } sqlite
                && sqlite.Message.Contains("LoanScenarios.BudgetId, LoanScenarios.NameKey", StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
