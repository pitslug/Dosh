using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Categories;

/// <summary>
/// One month a category's need is snoozed for (owner, 1 January 2027; docs/SPEC.md 4.47): in that month the category asks for
/// nothing. A row is the snooze and no row is none, so it ends by itself with its month. Written only by
/// <see cref="Budget.BudgetService.SnoozeAsync"/>; goes with its category.
/// </summary>
public sealed class NeedSnooze : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public Guid CategoryId { get; set; }

    /// <summary>The month's key (<see cref="Engine.YearMonth.Key"/>), as an allocation's.</summary>
    public int Month { get; set; }
}

public sealed class NeedSnoozeConfiguration : IEntityTypeConfiguration<NeedSnooze>
{
    public void Configure(EntityTypeBuilder<NeedSnooze> builder)
    {
        builder.ToTable("NeedSnoozes");
        builder.HasKey(s => s.Id);
        builder.HasIndex(s => new { s.CategoryId, s.Month }).IsUnique();
        builder.HasOne<Category>().WithMany().HasForeignKey(s => s.CategoryId).OnDelete(DeleteBehavior.Cascade);
    }
}
