using Budgeting.Api.Data;
using Budgeting.Api.Categories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Payees;

/// <summary>
/// A remembered payee. Names are unique ignoring case and surrounding or repeated spaces; the rule is held by
/// a unique index on <see cref="NormalisedName"/> so it works the same on every database.
/// </summary>
public sealed class Payee : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public required string Name { get; set; }
    public required string NormalisedName { get; set; }

    /// <summary>The category this payee was last given, offered when the payee is chosen again.</summary>
    public Guid? LastCategoryId { get; set; }

    public static string Normalise(string name) =>
        string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToUpperInvariant();
}

public sealed class PayeeConfiguration : IEntityTypeConfiguration<Payee>
{
    public void Configure(EntityTypeBuilder<Payee> builder)
    {
        builder.ToTable("Payees");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Name).HasMaxLength(200);
        builder.Property(p => p.NormalisedName).HasMaxLength(200);
        // Unique within a budget: two budgets can each have a payee of the same name (docs/SPEC.md 4.10).
        builder.HasIndex(p => new { p.BudgetId, p.NormalisedName }).IsUnique();
        builder.HasOne<Category>().WithMany().HasForeignKey(p => p.LastCategoryId).OnDelete(DeleteBehavior.SetNull);
    }
}
