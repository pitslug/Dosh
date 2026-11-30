using Budgeting.Api.Data;
using Budgeting.Api.Categories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Accounts;

public enum AccountGroup { Cash, Credit, Loan, Tracking }

public enum TrackingKind { Property, Super, Investment }

/// <summary>
/// A bank account, card, loan or tracked asset. There is deliberately no balance column: a balance is
/// always summed from transactions (or, for tracking accounts, read from the latest valuation).
/// </summary>
public sealed class Account : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public required string Name { get; set; }
    public AccountGroup Group { get; set; }
    public TrackingKind? TrackingKind { get; set; }

    /// <summary>The system-owned payment category of a card or loan; null for other groups.</summary>
    public Guid? PaymentCategoryId { get; set; }

    public bool IsClosed { get; set; }
    public int SortOrder { get; set; }
}

public sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> builder)
    {
        builder.ToTable("Accounts");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Name).HasMaxLength(200);
        builder.Property(a => a.Group).HasConversion<string>().HasMaxLength(20);
        builder.Property(a => a.TrackingKind).HasConversion<string>().HasMaxLength(20);
        builder.HasOne<Category>().WithMany().HasForeignKey(a => a.PaymentCategoryId).OnDelete(DeleteBehavior.Restrict);
    }
}
