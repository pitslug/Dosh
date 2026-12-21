using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Categories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Payees;

/// <summary>
/// A remembered payee (docs/SPEC.md 4.12). <see cref="Name"/> is the name shown. Every name it answers to, that one
/// included, is a <see cref="PayeeName"/> row; the unique index on those rows is the one rule that a name means one payee
/// within a budget. Only <see cref="PayeeDirectory"/> turns a name into a payee.
/// </summary>
public sealed class Payee : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public required string Name { get; set; }

    /// <summary>
    /// How the payee's category is read from its history (docs/SPEC.md 4.12, "The payee's category"): the category on most of its
    /// rows, or the one on its most recently dated row. Only the Payees window's PATCH sets it. No category is stored on a payee.
    /// </summary>
    public CategoryChoice CategoryChoice { get; set; } = CategoryChoice.MostUsed;

    /// <summary>
    /// The card or loan this payee pays (docs/SPEC.md 4.24, "Payments from the bank"), or null: money out of a cash account that
    /// a pull brings in for the payee comes in as "Payment: {account}". Set by the Payees window's PATCH and learned from an edit
    /// (<c>TransactionWriter</c>); undo takes a learned one back. A payee with it set is used.
    /// </summary>
    public Guid? PaymentAccountId { get; set; }

    /// <summary>
    /// A concurrency token that only a rename, a merge (both payees) and a delete increase, in <c>PayeeService</c>.
    /// It is not <see cref="IRevisioned"/>: the save override never moves it. Every other write to a payee (confirming it,
    /// its category choice) carries it unchanged, so such writes never clash with each other, only with a rename, merge or
    /// delete of the payee.
    /// </summary>
    public int Revision { get; set; }

    /// <summary>
    /// A payee a bank feed row made (docs/SPEC.md 4.12, "Provisional payees"): rows point at it as at any payee, but the
    /// payee lists and Delete unused leave it out. Set only when <c>IngestService.AddFedAsync</c> makes
    /// <see cref="PayeeDirectory"/> create the payee (and once, at start-up, by <see cref="ProvisionalPayeesBackfill"/>);
    /// cleared once and for good by <see cref="ProvisionalPayees.Confirm"/> when a row naming it is approved, a person or HTTP
    /// ingest names it, or the importer lands a row on it; a rename onto its name merges it away. Clearing it never raises
    /// <see cref="Revision"/>.
    /// </summary>
    public bool IsProvisional { get; set; }

    /// <summary>
    /// The one key a payee name is found and stored by: control characters made spaces (<see cref="Accounts.FieldLimits.Clean"/>,
    /// as the stored name is cleaned), case and runs of spaces ignored. Idempotent.
    /// </summary>
    public static string Normalise(string name) => LegacyKey(Accounts.FieldLimits.Clean(name) ?? "");

    /// <summary>
    /// The key a name had before control characters were cleaned (21 December 2026): a stored key holding one is still found by
    /// the same text (<see cref="PayeeDirectory"/>, the import planner), so a re-run never makes it again. Only lookups read it.
    /// </summary>
    public static string LegacyKey(string name) =>
        string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToUpperInvariant();

    /// <summary>
    /// The keys a name is looked up by: its key, then, when it differs, the key it had before cleaning. A key holding NUL is never
    /// a lookup key: Postgres refuses NUL in text, even as a query's parameter, so no such key was ever stored there, and sending
    /// one would fail the whole request.
    /// </summary>
    public static IReadOnlyList<string> LookupKeys(string name)
    {
        var key = Normalise(name);
        var legacy = LegacyKey(name);
        return key == legacy || legacy.Contains('\0') ? [key] : [key, legacy];
    }
}

/// <summary>How a payee's category is read from its history (docs/SPEC.md 4.12): most used (the default) or last used.</summary>
public enum CategoryChoice { MostUsed, LastUsed }

/// <summary>The one default for a stored choice the app cannot read (<c>StoredWordConverter</c>'s unknown value): most used.</summary>
public static class CategoryChoices
{
    /// <summary>Last used only when stored as last used; anything else, an unknown value included, is most used.</summary>
    public static CategoryChoice Effective(CategoryChoice stored) => stored == CategoryChoice.LastUsed ? CategoryChoice.LastUsed : CategoryChoice.MostUsed;
}

/// <summary>
/// One name a payee answers to: its own (the one whose <see cref="NormalisedName"/> is that of <see cref="Payee.Name"/>)
/// or an other name. Unique within a budget, ignoring case and surrounding or repeated spaces.
/// </summary>
public sealed class PayeeName : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public Guid PayeeId { get; set; }
    public required string Name { get; set; }
    public required string NormalisedName { get; set; }
}

public sealed class PayeeConfiguration : IEntityTypeConfiguration<Payee>
{
    public void Configure(EntityTypeBuilder<Payee> builder)
    {
        builder.ToTable("Payees");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Name).HasMaxLength(200);
        builder.Property(p => p.Revision).IsConcurrencyToken();
        builder.Property(p => p.CategoryChoice).HasConversion(new StoredWordConverter<CategoryChoice>()).HasMaxLength(20);
        builder.HasOne<Account>().WithMany().HasForeignKey(p => p.PaymentAccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class PayeeNameConfiguration : IEntityTypeConfiguration<PayeeName>
{
    public void Configure(EntityTypeBuilder<PayeeName> builder)
    {
        builder.ToTable("PayeeNames");
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Name).HasMaxLength(200);
        builder.Property(n => n.NormalisedName).HasMaxLength(200);
        // The one rule that a name means one payee: unique within a budget, so two budgets can each have it (4.10).
        builder.HasIndex(n => new { n.BudgetId, n.NormalisedName }).IsUnique();
        builder.HasIndex(n => n.PayeeId);
        builder.HasOne<Payee>().WithMany().HasForeignKey(n => n.PayeeId).OnDelete(DeleteBehavior.Cascade);
    }
}
