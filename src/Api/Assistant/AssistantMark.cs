using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Assistant;

/// <summary>
/// What the AI assistant did to one bank transaction (docs/SPEC.md 4.42, "The mark"): budget data, at most one a row, going with
/// the row by cascade. It records a decision, so whether it shows is judged on that decision by <see cref="Shows"/>, never on the
/// row's <c>Revision</c>, which reconciles, payee merges and the feed all raise. Written only by the assistant's two tools and
/// removed only by Checked (<see cref="AssistantChecked"/>): a mark that does not show still says a row was sent back.
/// </summary>
public sealed class AssistantMark : IBudgetOwned
{
    /// <summary>The marked transaction (top level), and the key: one mark a row.</summary>
    public Guid TransactionId { get; set; }

    public Guid BudgetId { get; set; }

    /// <summary>New on every write (<see cref="Record"/>), and a concurrency token: Checked names marks by it, so a mark written since it was read is left.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The row's category when the assistant left it. No foreign key: a category merged away hides the mark.</summary>
    public Guid? CategoryId { get; set; }

    /// <summary>Whether the row was income (Unallocated) when the assistant left it.</summary>
    public bool IsIncome { get; set; }

    /// <summary>The assistant chose the category; kept when it then approves the row.</summary>
    public bool GaveCategory { get; set; }

    /// <summary>The assistant approved the row.</summary>
    public bool Approved { get; set; }

    /// <summary>The day it was written.</summary>
    public DateOnly On { get; set; }

    /// <summary>
    /// A mark for <paramref name="row"/> as it stands now, the row's category and income taken from it. The assistant's tools
    /// (docs/SPEC.md 4.42) add it, or call <see cref="Record"/> on the one stored.
    /// </summary>
    public static AssistantMark For(Transaction row, bool gaveCategory, bool approved, DateOnly on)
    {
        var mark = new AssistantMark { TransactionId = row.Id };
        mark.Record(row, gaveCategory, approved, on);
        return mark;
    }

    /// <summary>Writes this mark again for <paramref name="row"/> as it stands now, with a new <see cref="Id"/>.</summary>
    public void Record(Transaction row, bool gaveCategory, bool approved, DateOnly on)
    {
        if (row.Id != TransactionId) throw new InvalidOperationException("A mark is written only for its own row.");
        Id = Guid.NewGuid();
        CategoryId = row.CategoryId;
        IsIncome = row.IsIncome;
        GaveCategory = gaveCategory;
        Approved = approved;
        On = on;
    }

    /// <summary>
    /// The one rule for whether a mark shows (docs/SPEC.md 4.42): the row, as stored, is neither a split (a line, or a parent with
    /// lines) nor a transfer (a lone leg included), still has the category and income the assistant left it with, and is waiting
    /// exactly when the mark does not say it approved it. <see cref="Showing"/> is the same rule in SQL.
    /// </summary>
    /// <param name="hasLines">Whether the row has split lines.</param>
    public bool Shows(Transaction row, bool hasLines) =>
        row.Id == TransactionId
        && row.SplitParentId is null && !hasLines
        && row.TransferAccountId is null && row.TransferPairId is null
        && row.CategoryId == CategoryId && row.IsIncome == IsIncome
        && row.NeedsApproval == !Approved;

    /// <summary>
    /// <see cref="Shows"/> as a query: the marks of the current budget that show. It stands beside the function, and
    /// <c>AssistantMarkTests</c> compares the two over every state. Learning (<see cref="Payees.PayeeDirectory.UsedCategoriesAsync"/>)
    /// reads it.
    /// </summary>
    public static IQueryable<AssistantMark> Showing(AppDbContext db)
    {
        var transactions = db.Set<Transaction>();
        var lines = db.Set<Transaction>().Where(l => l.SplitParentId != null);
        return db.Set<AssistantMark>().Where(m => transactions.Any(t =>
            t.Id == m.TransactionId
            && t.SplitParentId == null && !lines.Any(l => l.SplitParentId == t.Id)
            && t.TransferAccountId == null && t.TransferPairId == null
            && t.CategoryId == m.CategoryId && t.IsIncome == m.IsIncome
            && t.NeedsApproval == !m.Approved));
    }

    /// <summary>What a register row says the assistant did: <c>approved</c>, <c>categorised</c> or <c>both</c>.</summary>
    public string What => Approved ? GaveCategory ? "both" : "approved" : "categorised";
}

public sealed class AssistantMarkConfiguration : IEntityTypeConfiguration<AssistantMark>
{
    public void Configure(EntityTypeBuilder<AssistantMark> builder)
    {
        builder.ToTable("AssistantMarks");
        builder.HasKey(m => m.TransactionId);
        builder.Property(m => m.TransactionId).ValueGeneratedNever();
        builder.Property(m => m.Id).ValueGeneratedNever().IsConcurrencyToken();
        builder.HasIndex(m => m.Id).IsUnique();
        builder.HasOne<Transaction>().WithMany().HasForeignKey(m => m.TransactionId).OnDelete(DeleteBehavior.Cascade);
    }
}
