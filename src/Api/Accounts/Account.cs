using Budgeting.Api.Data;
using Budgeting.Api.Categories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Accounts;

public enum AccountGroup { Cash, Credit, Loan, Tracking }

public enum TrackingKind { Property, Super, Investment, Other }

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

    /// <summary>
    /// A concurrency token: every update of the account carries the value it was read with, so a write that decided on
    /// whether the account is closed (a hand hide of its payment category, <c>PaymentCategories.RequireCanHideAsync</c>)
    /// fails if a close or reopen landed since.
    /// </summary>
    public bool IsClosed { get; set; }

    public int SortOrder { get; set; }

    /// <summary>The id the account has in the source it was imported from, or null. Unique within a budget when set.</summary>
    public string? ExternalId { get; set; }

    /// <summary>
    /// A concurrency token raised only by a reconcile and by the undo or redo of a step that holds a reconciliation
    /// (docs/SPEC.md 4.14), so of an undo and a new reconcile racing each other one fails. Never raised by the save override.
    /// </summary>
    public int ReconcileRevision { get; set; }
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
        builder.Property(a => a.ExternalId).HasMaxLength(FieldLimits.ExternalId);
        builder.Property(a => a.ReconcileRevision).IsConcurrencyToken();
        builder.Property(a => a.IsClosed).IsConcurrencyToken();
        // Nulls are distinct in a unique index on sqlite and Postgres, so only ids that are set must differ.
        builder.HasIndex(a => new { a.BudgetId, a.ExternalId }).IsUnique();
        builder.HasOne<Category>().WithMany().HasForeignKey(a => a.PaymentCategoryId).OnDelete(DeleteBehavior.Restrict);
    }
}
