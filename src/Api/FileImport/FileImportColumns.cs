using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.FileImport;

/// <summary>
/// The CSV columns an account's bank file import last used (docs/SPEC.md 4.31, "Columns"): budget data, one row per account,
/// written only by the import itself (<see cref="FileImportService"/>), never by the YNAB importer. Column indexes are 0-based, as
/// <see cref="CsvColumns"/> has them. A stored date order the app cannot read makes the row unreadable: the next import guesses.
/// </summary>
public sealed class FileImportColumns : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public Guid AccountId { get; set; }
    public bool HasHeadings { get; set; }
    public int DateColumn { get; set; }
    public int? AmountColumn { get; set; }
    public int? OutColumn { get; set; }
    public int? InColumn { get; set; }
    public int DescriptionColumn { get; set; }
    public int? NoteColumn { get; set; }
    public DateOrder DateOrder { get; set; }
    public bool ReverseAmounts { get; set; }

    /// <summary>The number of columns the person confirmed (2 to 50).</summary>
    public int Width { get; set; }

    /// <summary>The stored columns, or null when they do not make a reader's columns (a date order or a shape the app cannot read).</summary>
    public CsvColumns? Read()
    {
        if (!Enum.IsDefined(DateOrder)) return null;
        var amounts = AmountColumn is not null ? OutColumn is null && InColumn is null : OutColumn is not null || InColumn is not null;
        if (!amounts || DateColumn < 0 || DescriptionColumn < 0 || Width is < 2 or > 50) return null;
        return new CsvColumns(HasHeadings, DateColumn, AmountColumn, OutColumn, InColumn, DescriptionColumn, NoteColumn, DateOrder, ReverseAmounts, Width);
    }

    /// <summary>Stores <paramref name="columns"/> as the account's.</summary>
    public void Set(CsvColumns columns)
    {
        HasHeadings = columns.HasHeadings;
        DateColumn = columns.Date;
        AmountColumn = columns.Amount;
        OutColumn = columns.Out;
        InColumn = columns.In;
        DescriptionColumn = columns.Description;
        NoteColumn = columns.Note;
        DateOrder = columns.DateOrder;
        ReverseAmounts = columns.ReverseAmounts;
        Width = columns.Width;
    }
}

public sealed class FileImportColumnsConfiguration : IEntityTypeConfiguration<FileImportColumns>
{
    public void Configure(EntityTypeBuilder<FileImportColumns> builder)
    {
        builder.ToTable("FileImportColumns");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.DateOrder).HasConversion(new StoredWordConverter<DateOrder>()).HasMaxLength(20);
        builder.HasIndex(c => c.AccountId).IsUnique();
        builder.HasOne<Account>().WithMany().HasForeignKey(c => c.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
