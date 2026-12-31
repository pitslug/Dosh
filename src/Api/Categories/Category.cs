using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Categories;

public enum CategoryKind { Normal, CardPayment, LoanPayment }

/// <summary>
/// How much a category matters when money is short (SPEC 4.6). Fund underfunded tops up critical categories first,
/// then critical savings, then important, then flexible; <c>Savings</c> is flexible savings, a goal nothing funds unasked (4.46: money
/// put away, whose need <see cref="SavingsRule"/> limits). The order of the values is that funding order; they are stored as words.
/// </summary>
public enum CategoryPriority { Critical, CriticalSavings, Important, Flexible, Savings }

/// <summary>Reads a stored priority. One this version does not know (a word a later version wrote) reads as Important, the default a new category has.</summary>
public static class CategoryPriorities
{
    public static CategoryPriority Read(string stored) => Data.StoredWordConverter<CategoryPriority>.Read(stored) is var p && Enum.IsDefined(p) ? p : CategoryPriority.Important;
}

/// <summary>
/// The system kind of a group that holds payment categories. Payment groups are found only by this, never by name, so the
/// owner may rename them (docs/SPEC.md 4.9).
/// </summary>
public enum PaymentGroupKind { CardPayments, LoanPayments }

/// <summary>A heading in the budget that holds categories.</summary>
public sealed class CategoryGroup : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public required string Name { get; set; }
    public int SortOrder { get; set; }

    /// <summary>
    /// Set only on the group <c>PaymentCategories</c> creates to hold card or loan payment categories; null on every
    /// other group. Never set or cleared through the API.
    /// </summary>
    public PaymentGroupKind? SystemKind { get; set; }

    /// <summary>The id the group has in the source it was imported from, or null. Unique within a budget when set.</summary>
    public string? ExternalId { get; set; }
}

/// <summary>
/// A budget category, or a line item under one when <see cref="ParentId"/> is set (one level only).
/// Money is allocated and spent only on leaves: categories with no line items.
/// </summary>
public sealed class Category : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public Guid GroupId { get; set; }
    public Guid? ParentId { get; set; }
    public required string Name { get; set; }
    public CategoryKind Kind { get; set; }

    /// <summary>Critical, important (the default) or flexible; decides who is funded first when money is short.</summary>
    public CategoryPriority Priority { get; set; } = CategoryPriority.Important;
    public int SortOrder { get; set; }
    public bool IsHidden { get; set; }

    /// <summary>
    /// The owner's nomination of this category as the budget's monthly buffer (docs/SPEC.md 2.2, 4.9). At most one per
    /// budget is set through the API; whether it is in effect is decided only by <c>MonthlyBufferRule</c>. An import never
    /// sets or clears it.
    /// </summary>
    public bool IsMonthlyBuffer { get; set; }

    /// <summary>The id the category has in the source it was imported from, or null. Unique within a budget when set.</summary>
    public string? ExternalId { get; set; }

    /// <summary>
    /// A concurrency token raised only by <c>CategoryService</c>, on every change to which line items the category holds (one
    /// created under it, moved under it or away, or deleted). A write that judged the category a leaf and gives a row this
    /// category holds it at the version read (<see cref="CategoryRules.HoldAsLeaf"/>), so a line item gained before its save
    /// makes it fail: a row never lands on a category with line items. Nothing else raises it, so routine writes never clash.
    /// </summary>
    public int ItemsVersion { get; set; }
}

public sealed class CategoryGroupConfiguration : IEntityTypeConfiguration<CategoryGroup>
{
    public void Configure(EntityTypeBuilder<CategoryGroup> builder)
    {
        builder.ToTable("CategoryGroups");
        builder.HasKey(g => g.Id);
        builder.Property(g => g.Name).HasMaxLength(200);
        builder.Property(g => g.ExternalId).HasMaxLength(Accounts.FieldLimits.ExternalId);
        builder.Property(g => g.SystemKind).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(g => new { g.BudgetId, g.ExternalId }).IsUnique();
    }
}

public sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> builder)
    {
        builder.ToTable("Categories");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Name).HasMaxLength(200);
        builder.Property(c => c.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(c => c.Priority).HasConversion(p => p.ToString(), s => CategoryPriorities.Read(s)).HasMaxLength(20);
        builder.Property(c => c.ExternalId).HasMaxLength(Accounts.FieldLimits.ExternalId);
        builder.HasIndex(c => new { c.BudgetId, c.ExternalId }).IsUnique();
        builder.Property(c => c.ItemsVersion).IsConcurrencyToken();
        builder.HasOne<CategoryGroup>().WithMany().HasForeignKey(c => c.GroupId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Category>().WithMany().HasForeignKey(c => c.ParentId).OnDelete(DeleteBehavior.Restrict);
    }
}
