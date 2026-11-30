using Budgeting.Api.Data;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Payees;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Transactions;

public enum TransactionState { Uncleared, Cleared, Reconciled }

/// <summary>
/// One line of money on one account. Shapes:
/// <list type="bullet">
/// <item>A plain row: a category, or income, or neither (waiting to be categorised).</item>
/// <item>A transfer: two rows, one per account, sharing <see cref="TransferPairId"/>.</item>
/// <item>A split: a parent with no category and child rows (<see cref="SplitParentId"/> set) that carry the
/// categories and add up to the parent. Balances sum only rows with no <see cref="SplitParentId"/>.</item>
/// </list>
/// </summary>
public sealed class Transaction : IBudgetOwned, IRevisioned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public Guid AccountId { get; set; }
    public DateOnly Date { get; set; }
    public long AmountCents { get; set; }
    public Guid? PayeeId { get; set; }
    public Guid? CategoryId { get; set; }
    public string Memo { get; set; } = "";
    public TransactionState State { get; set; }

    /// <summary>Arrived from the bank and not yet approved. Approving is clearing.</summary>
    public bool NeedsApproval { get; set; }

    public bool IsIncome { get; set; }
    public bool IsStartingBalance { get; set; }

    /// <summary>
    /// The balancing row reconcile adds. On a card or loan it may stay uncategorised, like a starting balance
    /// (SPEC 3); on a cash account it is income.
    /// </summary>
    public bool IsBalancing { get; set; }
    public string? ImportId { get; set; }
    public Guid? TransferAccountId { get; set; }
    public Guid? TransferPairId { get; set; }
    public Guid? SplitParentId { get; set; }

    /// <summary>The bill or pay this row settles. Unused until scheduled items exist.</summary>
    public Guid? ScheduledItemId { get; set; }

    /// <summary>The occurrence of that bill or pay this row settles. Unused until scheduled items exist.</summary>
    public DateOnly? ScheduledDate { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// The concurrency token (SPEC 4.11): 0 when added, one more on every save that changes the row (the save
    /// override in <c>AppDbContext</c> does it). Never set by feature code.
    /// </summary>
    public int Revision { get; set; }

    /// <summary>
    /// <see cref="ImportHashing.Compute(Transaction, string?, IEnumerable{Transaction})"/> of the row's own fields as an import last wrote them, or null. The row is
    /// "untouched here" while its fields still hash to this value.
    /// </summary>
    public string? ImportHash { get; set; }

    public bool IsTransfer => TransferAccountId is not null;
}

/// <summary>
/// Left behind when an imported transaction is deleted, so re-running the import never brings it back.
/// </summary>
public sealed class ImportTombstone : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public Guid AccountId { get; set; }
    public required string ImportId { get; set; }
}

public sealed class TransactionConfiguration : IEntityTypeConfiguration<Transaction>
{
    public void Configure(EntityTypeBuilder<Transaction> builder)
    {
        builder.ToTable("Transactions");
        builder.HasKey(t => t.Id);
        builder.Ignore(t => t.IsTransfer);
        builder.Property(t => t.Memo).HasMaxLength(1000);
        builder.Property(t => t.State).HasConversion<string>().HasMaxLength(20);
        builder.Property(t => t.ImportId).HasMaxLength(300);
        builder.Property(t => t.Revision).IsConcurrencyToken();
        builder.Property(t => t.ImportHash).HasMaxLength(ImportHashing.Length);

        // Sqlite and Postgres both treat nulls as distinct in a unique index, so hand-entered rows (no
        // ImportId) never collide and no provider-specific filter is needed.
        builder.HasIndex(t => new { t.AccountId, t.ImportId }).IsUnique();
        builder.HasIndex(t => t.TransferPairId);
        builder.HasIndex(t => t.SplitParentId);
        builder.HasIndex(t => t.CategoryId);

        builder.HasOne<Account>().WithMany().HasForeignKey(t => t.AccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Account>().WithMany().HasForeignKey(t => t.TransferAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Category>().WithMany().HasForeignKey(t => t.CategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Payee>().WithMany().HasForeignKey(t => t.PayeeId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Transaction>().WithMany().HasForeignKey(t => t.SplitParentId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ImportTombstoneConfiguration : IEntityTypeConfiguration<ImportTombstone>
{
    public void Configure(EntityTypeBuilder<ImportTombstone> builder)
    {
        builder.ToTable("ImportTombstones");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.ImportId).HasMaxLength(300);
        builder.HasIndex(t => new { t.AccountId, t.ImportId }).IsUnique();
        builder.HasOne<Account>().WithMany().HasForeignKey(t => t.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
