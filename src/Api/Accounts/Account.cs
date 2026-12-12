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

    /// <summary>
    /// The account's kind. A concurrency token: a hand write judged a transaction's shape against the kind it read, and holds the
    /// account at it (<see cref="HoldKind"/>), so a kind change landing before its save makes it fail (docs/SPEC.md 4.8). Hand writes
    /// are not serialisable, so the kind change's own "no transactions" check cannot see one on its way.
    /// </summary>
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

    /// <summary>
    /// Holds the account for the coming save at the kind it was read with: the update changes nothing, but carries the kind (and the
    /// account's other tokens) as its condition. Every hand write and the ingest endpoint hold each account a transaction they judge
    /// names (<c>ShapeFacts.LoadAsync</c>), as do undo and redo.
    /// </summary>
    public static void HoldKind(AppDbContext db, Account account) => db.Entry(account).Property(a => a.Group).IsModified = true;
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
        builder.Property(a => a.Group).IsConcurrencyToken();
        // Nulls are distinct in a unique index on sqlite and Postgres, so only ids that are set must differ.
        builder.HasIndex(a => new { a.BudgetId, a.ExternalId }).IsUnique();
        builder.HasOne<Category>().WithMany().HasForeignKey(a => a.PaymentCategoryId).OnDelete(DeleteBehavior.Restrict);
    }
}
