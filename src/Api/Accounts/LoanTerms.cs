using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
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

    /// <summary>
    /// The loan's next repayment while its payment category shows no need by a date (a weekly, fortnightly or monthly need,
    /// none, one that cannot be read, or a loan still waiting for <c>LoanRepaymentBackfill</c>). One holder at a time
    /// (docs/SPEC.md 4.8): null whenever a need by a date is shown, which then holds the date. Written only by
    /// <c>LoanRepaymentBill.SyncAsync</c> (a date the owner sends) and <c>OneNeed.KeepOneLoanDate</c> (the hand-over).
    /// </summary>
    public DateOnly? OwnNextDue { get; set; }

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

    /// <summary>The highest rate taken: 100%.</summary>
    public const int MaxBasisPoints = 10_000;

    /// <summary>Integer basis points: 5.50% is 550.</summary>
    public int RateBasisPoints { get; set; }

    /// <summary>Returns the rate, or refuses one outside 0 to 100% with a 400.</summary>
    public static int Check(int basisPoints) => basisPoints is < 0 or > MaxBasisPoints
        ? throw ApiProblem.BadInput("A loan rate must be between 0% and 100%.")
        : basisPoints;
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
