using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Accounts;

public enum LoanFrequency { Weekly, Fortnightly, Monthly }

/// <summary>The repayment terms of a loan account. One row per loan.</summary>
public sealed class LoanTerms : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public Guid AccountId { get; set; }
    public long RepaymentCents { get; set; }
    public LoanFrequency Frequency { get; set; }
    public DateOnly NextDue { get; set; }

    /// <summary>A cash account whose balance offsets the loan for interest.</summary>
    public Guid? OffsetAccountId { get; set; }

    /// <summary>
    /// True once the loan's payment category has had a need (its repayment, or one the owner set), so a loan with terms and
    /// no need tells "never had one" (false: <c>LoanRepaymentBill.SyncAsync</c> creates the repayment) from "the owner
    /// removed it" (true: it stays removed, owner, 3 December 2026). Set only by <c>LoanRepaymentBill.SyncAsync</c>.
    /// </summary>
    public bool RepaymentNeedMade { get; set; }
}

/// <summary>
/// One entry in a loan's rate history. A rate change adds a row from a date; it never rewrites earlier
/// rows, so earlier repayments keep the rate they were made at.
/// </summary>
public sealed class LoanRate : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public Guid AccountId { get; set; }
    public DateOnly FromDate { get; set; }

    /// <summary>Integer basis points: 5.50% is 550.</summary>
    public int RateBasisPoints { get; set; }
}

public sealed class LoanTermsConfiguration : IEntityTypeConfiguration<LoanTerms>
{
    public void Configure(EntityTypeBuilder<LoanTerms> builder)
    {
        builder.ToTable("LoanTerms");
        builder.HasKey(l => l.Id);
        builder.HasIndex(l => l.AccountId).IsUnique();
        builder.Property(l => l.Frequency).HasConversion<string>().HasMaxLength(20);
        builder.HasOne<Account>().WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Account>().WithMany().HasForeignKey(l => l.OffsetAccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class LoanRateConfiguration : IEntityTypeConfiguration<LoanRate>
{
    public void Configure(EntityTypeBuilder<LoanRate> builder)
    {
        builder.ToTable("LoanRates");
        builder.HasKey(r => r.Id);
        builder.HasIndex(r => new { r.AccountId, r.FromDate }).IsUnique();
        builder.HasOne<Account>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
