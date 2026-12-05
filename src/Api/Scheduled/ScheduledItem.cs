using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Categories;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Scheduled;

public enum ScheduledKind { Bill, Pay }

/// <summary>
/// The base patterns of the engine's <see cref="Schedule"/>, one for one. <see cref="Once"/> is a need by a date that does not
/// repeat: made only in the need window, never a pay, and stored with its save-from month (<see cref="ScheduledItem.SaveFrom"/>).
/// </summary>
public enum SchedulePatternKind { EveryNWeeks, MonthlyOnDay, MonthlyLastDay, MonthlyNthWeekday, TwiceMonthly, Once }

/// <summary>
/// A bill, which the owner sees as a need by a date (an amount a category needs by each date of a schedule), or a pay
/// (an estimate of income on a schedule, for the cash projection only). Neither is ever linked to a transaction
/// (docs/SPEC.md 4.15). The schedule fields map one for one onto the engine's <see cref="Schedule"/>; fields the pattern
/// does not use are null. Nothing dated before <see cref="StartDate"/> is ever due or expected.
/// </summary>
public sealed class ScheduledItem : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public ScheduledKind Kind { get; set; }
    public required string Name { get; set; }

    /// <summary>The amount each time, never negative. Bills are money out and pays money in.</summary>
    public long AmountCents { get; set; }

    /// <summary>The category whose need a bill is. Always null for a pay.</summary>
    public Guid? CategoryId { get; set; }

    /// <summary>Top up (the default) or set aside, for a bill. A pay stores <see cref="NeedMode.TopUp"/> and ignores it.</summary>
    public NeedMode Mode { get; set; } = NeedMode.TopUp;

    public DateOnly StartDate { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// True only while a loan's repayment is off because its loan was closed (<c>LoanRepaymentBill.SetActiveAsync</c>), so
    /// reopening the loan switches it back on. A repayment the owner switched off has it false and stays off on reopening.
    /// </summary>
    public bool SwitchedOffByClose { get; set; }

    /// <summary>
    /// The owner switching the item on or off. A change of state is the owner's own choice, so it is no longer an off that
    /// a loan's close made; sending the state it already has changes nothing.
    /// </summary>
    public void SetActiveByOwner(bool active)
    {
        if (IsActive == active) return;
        IsActive = active;
        SwitchedOffByClose = false;
    }

    public SchedulePatternKind Pattern { get; set; }

    /// <summary>
    /// For every-n-weeks, a date it falls on; for the monthly patterns, only the month counts; for <see cref="SchedulePatternKind.Once"/>,
    /// the one date, held as given (and equal to <see cref="StartDate"/>).
    /// </summary>
    public DateOnly? Anchor { get; set; }

    /// <summary>
    /// The month saving starts for a need by a date that does not repeat, stored as that month's first day; set if and only if the
    /// pattern is <see cref="SchedulePatternKind.Once"/> (<c>ScheduledRules.OneOffRefusalAsync</c>). Every writer of
    /// <see cref="Pattern"/> clears it for any other pattern (<c>ScheduleMapping.Apply</c>).
    /// </summary>
    public DateOnly? SaveFrom { get; set; }

    /// <summary>Weeks for every-n-weeks; months for the monthly patterns.</summary>
    public int? EveryN { get; set; }

    public int? DayOfMonth { get; set; }
    public int? SecondDayOfMonth { get; set; }
    public WeekOfMonth? Nth { get; set; }
    public DayOfWeek? Weekday { get; set; }
    public int OffsetDays { get; set; }
    public WeekendRule WeekendRule { get; set; }
}

public sealed class ScheduledItemConfiguration : IEntityTypeConfiguration<ScheduledItem>
{
    public void Configure(EntityTypeBuilder<ScheduledItem> builder)
    {
        builder.ToTable("ScheduledItems");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Name).HasMaxLength(FieldLimits.Name);
        builder.Property(s => s.Kind).HasConversion(new StoredWordConverter<ScheduledKind>()).HasMaxLength(20);
        builder.Property(s => s.Pattern).HasConversion(new StoredWordConverter<SchedulePatternKind>()).HasMaxLength(30);
        builder.Property(s => s.Nth).HasConversion(new StoredWordConverter<WeekOfMonth>()).HasMaxLength(20);
        builder.Property(s => s.Weekday).HasConversion(new StoredWordConverter<DayOfWeek>()).HasMaxLength(20);
        builder.Property(s => s.WeekendRule).HasConversion(new StoredWordConverter<WeekendRule>()).HasMaxLength(30);
        builder.Property(s => s.Mode).HasConversion(new StoredWordConverter<NeedMode>()).HasMaxLength(20);
        // One need by a date per category, backing OneNeed in the database. A pay has no category, and the filter leaves
        // pays out whatever they hold.
        builder.HasIndex(s => s.CategoryId).IsUnique().HasFilter(@"""Kind"" = 'Bill'");
        builder.HasOne<Category>().WithMany().HasForeignKey(s => s.CategoryId).OnDelete(DeleteBehavior.Restrict);
    }
}
