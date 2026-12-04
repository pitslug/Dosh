using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Categories;

/// <summary>
/// Another source id a category answers to (owner, 4 December 2026; docs/SPEC.md 4.9 "Merging a category", 4.11 "Running it
/// again"): a merge keeps the merged-away category's import id, and every alias it had, on the category it was merged into, so
/// a re-run of the import finds that category for the source's id instead of creating the merged category again. Written only
/// by <see cref="CategoryMerge"/>; read by the import planner beside <see cref="Category.ExternalId"/>. Goes with its category.
/// </summary>
public sealed class CategoryAlias : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public Guid CategoryId { get; set; }
    public required string ExternalId { get; set; }
}

public sealed class CategoryAliasConfiguration : IEntityTypeConfiguration<CategoryAlias>
{
    public void Configure(EntityTypeBuilder<CategoryAlias> builder)
    {
        builder.ToTable("CategoryAliases");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.ExternalId).HasMaxLength(Accounts.FieldLimits.ExternalId);
        builder.HasIndex(a => new { a.BudgetId, a.ExternalId }).IsUnique();
        builder.HasOne<Category>().WithMany().HasForeignKey(a => a.CategoryId).OnDelete(DeleteBehavior.Cascade);
    }
}
