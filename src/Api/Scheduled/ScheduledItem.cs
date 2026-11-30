using Budgeting.Api.Data;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Transactions;
using Budgeting.Engine.Scheduling;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Scheduled;

public enum ScheduledKind { Bill, Pay }

/// <summary>The base patterns of the engine's <see cref="Schedule"/>, one for one.</summary>
public enum SchedulePatternKind { EveryNWeeks, MonthlyOnDay, MonthlyLastDay, MonthlyNthWeekday, TwiceMonthly }

/// <summary>
/// A bill (money out of a category on a schedule) or a pay (income on a schedule). The schedule fields map one
/// for one onto the engine's <see cref="Schedule"/>; fields the pattern does not use are null.
/// Nothing dated before <see cref="StartDate"/> is ever expected or owed.
/// </summary>
public sealed class ScheduledItem : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public ScheduledKind Kind { get; set; }
    public required string Name { get; set; }

    /// <summary>The amount each time, never negative. Bills are money out and pays money in.</summary>
    public long AmountCents { get; set; }

    /// <summary>The category a bill is paid from. Always null for a pay.</summary>
    public Guid? CategoryId { get; set; }

    /// <summary>The account the money usually moves on; its register shows the expected rows.</summary>
    public Guid? AccountId { get; set; }

    public DateOnly StartDate { get; set; }
    public bool IsActive { get; set; } = true;

    public SchedulePatternKind Pattern { get; set; }

    /// <summary>For every-n-weeks, a date it falls on; for the monthly patterns, only the month counts.</summary>
    public DateOnly? Anchor { get; set; }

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
        builder.Property(s => s.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(s => s.Pattern).HasConversion<string>().HasMaxLength(30);
        builder.Property(s => s.Nth).HasConversion<string>().HasMaxLength(20);
        builder.Property(s => s.Weekday).HasConversion<string>().HasMaxLength(20);
        builder.Property(s => s.WeekendRule).HasConversion<string>().HasMaxLength(30);
        builder.HasIndex(s => s.CategoryId);
        builder.HasOne<Category>().WithMany().HasForeignKey(s => s.CategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Account>().WithMany().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Restrict);

        // The occurrence a transaction settles (SPEC 3). Configured from this side so the transactions feature
        // needs no reference to scheduled items.
        builder.HasMany<Transaction>().WithOne().HasForeignKey(t => t.ScheduledItemId).OnDelete(DeleteBehavior.Restrict);
    }
}
