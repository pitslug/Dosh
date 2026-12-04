using Budgeting.Api.Data;
using Budgeting.Engine.Needs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Categories;

/// <summary>Money allocated to a leaf category in a month. No endpoint yet; the budget package adds it.</summary>
public sealed class Allocation : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }

    /// <summary>The month as yyyymm, for example 202612.</summary>
    public int Month { get; set; }

    public Guid CategoryId { get; set; }
    public long AmountCents { get; set; }
}

/// <summary>
/// Weekly, Fortnightly and Monthly are <see cref="Need"/> rows; Bill is reported for a category paid by a scheduled bill
/// and is never stored here. Stored by name; Fortnightly is last so the numbers of the others never change.
/// </summary>
/// <summary>
/// A need's kind. A stored <c>Need</c> row is only ever weekly, monthly or fortnightly (<c>CategoryNeedService</c>
/// refuses the rest, and a stored row of any other kind makes the budget read throw); <c>Bill</c> names a need by a date and
/// <c>Buffer</c> the monthly buffer's synthesised need, both in the read only.
/// </summary>
public enum NeedKind { Weekly, Monthly, Bill, Fortnightly, Buffer }

/// <summary>A weekly, fortnightly or monthly "Needed" amount on a leaf category. At most one per category.</summary>
public sealed class Need : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public Guid CategoryId { get; set; }
    public NeedKind Kind { get; set; }
    public long AmountCents { get; set; }

    /// <summary>Top up (money carried in counts towards the month) or set aside (it does not). SPEC 2.2.</summary>
    public NeedMode Mode { get; set; } = NeedMode.TopUp;
}

public sealed class AllocationConfiguration : IEntityTypeConfiguration<Allocation>
{
    public void Configure(EntityTypeBuilder<Allocation> builder)
    {
        builder.ToTable("Allocations");
        builder.HasKey(a => a.Id);
        builder.HasIndex(a => new { a.Month, a.CategoryId }).IsUnique();
        builder.HasOne<Category>().WithMany().HasForeignKey(a => a.CategoryId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class NeedConfiguration : IEntityTypeConfiguration<Need>
{
    public void Configure(EntityTypeBuilder<Need> builder)
    {
        builder.ToTable("Needs");
        builder.HasKey(n => n.Id);
        builder.HasIndex(n => n.CategoryId).IsUnique();
        builder.Property(n => n.Kind).HasConversion(new StoredWordConverter<NeedKind>()).HasMaxLength(20);
        builder.Property(n => n.Mode).HasConversion(new StoredWordConverter<NeedMode>()).HasMaxLength(20);
        builder.HasOne<Category>().WithMany().HasForeignKey(n => n.CategoryId).OnDelete(DeleteBehavior.Cascade);
    }
}
