using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Budget;

/// <summary>
/// What made a change to a month's allocation (docs/SPEC.md 4.6, "Changes this month"). Stored by name in a column of 20
/// characters, so no name may be longer. <see cref="FundedOthers"/> is the source of fund underfunded from a category.
/// <see cref="MovedWithSpending"/>: an allocation a category change moved with the spending it moved (owner, 5 December 2026).
/// <see cref="FundedUntilPay"/>: fund until next pay (owner, 6 December 2026); from a category, the source's row is <see cref="FundedOthers"/>.
/// </summary>
public enum AllocationChangeKind { Set, MovedOut, MovedIn, FundedUnderfunded, FundedPeriod, Undone, Redone, FundedOthers, ReturnedOnHide, MovedWithSpending, FundedUntilPay }

/// <summary>
/// One change to one category's allocation in one month, as the moves list shows it (owner, 3 December 2026). Budget data,
/// display only: no budget figure reads it and the engine never sees it. Written only by <see cref="AllocationLog"/>, in the
/// save of the allocation write it describes; the importer and ingest never write one, so the list can have gaps, which the
/// read shows (<see cref="AllocationMoves"/>).
/// </summary>
public sealed class AllocationChange : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }

    /// <summary>The month as yyyymm, for example 202612.</summary>
    public int Month { get; set; }

    public Guid CategoryId { get; set; }
    public long BeforeCents { get; set; }
    public long AfterCents { get; set; }
    public AllocationChangeKind Kind { get; set; }

    /// <summary>
    /// For a move, the category on the other side; for fund underfunded from a category, on each funded row, the category
    /// the money came from; for an allocation moved with spending, the one category on the other side in that month, if
    /// there is exactly one. Null means Unallocated, or no other side (or several). No foreign key and never nulled:
    /// a category deleted since is read as one.
    /// </summary>
    public Guid? OtherCategoryId { get; set; }

    /// <summary>UTC time as ticks from the injected clock, for display only: the list is ordered by <see cref="Sequence"/>.</summary>
    public long AtTicks { get; set; }

    /// <summary>
    /// The row's place in the order changes were saved: on Postgres an identity column the database assigns (rising across
    /// the whole table, read-free for the write); on sqlite one more than the last of its category and month, set by
    /// <see cref="AllocationLog"/>. Unique per category and month. The list is ordered by it, never by the clock, so a clock
    /// stepped backwards between two writes cannot reorder them.
    /// </summary>
    public long Sequence { get; set; }
}

public sealed class AllocationChangeConfiguration : IEntityTypeConfiguration<AllocationChange>
{
    public void Configure(EntityTypeBuilder<AllocationChange> builder)
    {
        builder.ToTable("AllocationChanges");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Kind).HasConversion<string>().HasMaxLength(20);
        // A category's history goes with it, as its need does.
        builder.HasOne<Category>().WithMany().HasForeignKey(c => c.CategoryId).OnDelete(DeleteBehavior.Cascade);
        // On Postgres the database gives it (an identity column), so the write reads nothing of this table; sqlite has no
        // sequence for a column that is not the key, and AllocationLog sets it there (one writer at a time, so no clash).
        builder.Property(c => c.Sequence).UseIdentityByDefaultColumn();
        builder.HasIndex(c => new { c.CategoryId, c.Month, c.Sequence }).IsUnique();
    }
}
