using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Undo;

/// <summary>A register step holds whole transactions; an allocation step holds allocations. Never both.</summary>
public enum UndoKind { Register, Allocation }

/// <summary>
/// One change a person made that they may undo or redo (docs/SPEC.md 4.14). Budget data. <see cref="Rows"/> is JSON
/// written and read only by <see cref="UndoJournal"/>: never returned by an endpoint and never logged.
/// </summary>
public sealed class UndoStep : IBudgetOwned
{
    /// <summary>
    /// The format the code writes. A migration that adds or drops a stored column on <c>Transaction</c> or <c>Allocation</c>
    /// raises it or deletes every step; a step of another format answers <c>undo_step_gone</c>. 2 since the links to bills
    /// and pays were dropped (docs/SPEC.md 4.15).
    /// </summary>
    public const int CurrentFormat = 2;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }

    /// <summary>The person who made the change. No foreign key: the fixed test admin has no user row.</summary>
    public Guid UserId { get; set; }

    /// <summary>UTC time as ticks from the injected clock, so steps order in SQL on both databases (then by id).</summary>
    public long CreatedTicks { get; set; }

    public UndoKind Kind { get; set; }
    public int Format { get; set; } = CurrentFormat;

    /// <summary>A concurrency token: flips on every undo and redo, so two undos of one step cannot both land.</summary>
    public bool IsUndone { get; set; }

    public string Rows { get; set; } = "";
}

public sealed class UndoStepConfiguration : IEntityTypeConfiguration<UndoStep>
{
    public void Configure(EntityTypeBuilder<UndoStep> builder)
    {
        builder.ToTable("UndoSteps");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(s => s.IsUndone).IsConcurrencyToken();
        builder.HasIndex(s => new { s.BudgetId, s.UserId, s.CreatedTicks });
    }
}
