using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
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
    /// True when the name index refused the save: another scenario took the name between the check and the save.
    /// </summary>
    public static bool IsNameClash(Exception? e) => UniqueClash.On(e, NameKeyUnique);

    private static readonly UniqueIndex NameKeyUnique = UniqueIndex.Named(NameKeyIndex, "LoanScenarios.BudgetId, LoanScenarios.NameKey");
}
