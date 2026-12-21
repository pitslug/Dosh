using Budgeting.Api.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Budgets;

/// <summary>
/// One complete, separate set of household data (docs/SPEC.md 4.10). Belongs to the instance, not to a budget, so
/// it is never filtered. Outside this namespace the name <c>Budget</c> is the <c>Budgeting.Api.Budget</c> namespace,
/// so other code refers to this type through an alias.
/// </summary>
public sealed class Budget
{
    public const int MaxNameLength = 60;
    public const string FirstBudgetName = "Budget";

    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }

    /// <summary>The name trimmed and upper-cased, unique, so two budgets never differ only by case.</summary>
    public required string NormalisedName { get; set; }

    /// <summary>Weekly and fortnightly needs count how many times this weekday falls in a month (SPEC 2.2).</summary>
    public DayOfWeek WeekCountWeekday { get; set; } = DayOfWeek.Friday;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Where the budget was imported from (SPEC 4.11), for example <c>ynab</c>; null for a budget never imported into.</summary>
    public string? ImportSource { get; set; }

    /// <summary>The source's id for what was imported (the plan id), set by the first import; null until then.</summary>
    public string? ImportSourceId { get; set; }

    public const int ImportSourceLength = 20;

    public static string Normalise(string name) => name.Trim().ToUpperInvariant();

    /// <summary>The problem with a proposed name, or null: 1 to 60 characters after trimming.</summary>
    public static string? ValidateName(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0) return "A budget needs a name.";
        if (trimmed.Length > MaxNameLength) return $"A budget's name can be at most {MaxNameLength} characters.";
        // Postgres refuses NUL in text; no name needs a control character.
        if (trimmed.Any(char.IsControl)) return "A budget's name cannot hold control characters such as tabs or line breaks.";
        return null;
    }

    public static Budget Create(string name, DateTimeOffset createdAt) =>
        new() { Name = name.Trim(), NormalisedName = Normalise(name), CreatedAt = createdAt };
}

/// <summary>A member's sight of a budget. Admins see every budget whatever rows they have.</summary>
public sealed class BudgetAccess
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid BudgetId { get; set; }

    /// <summary>True: the person may change the budget. False: view only (docs/SPEC.md 4.39).</summary>
    public required bool CanEdit { get; set; }
}

/// <summary>A budget an invite will give its new user once accepted.</summary>
public sealed class InviteBudget
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid InviteId { get; set; }
    public Guid BudgetId { get; set; }

    /// <summary>The access the new user is given: can edit, or view only (docs/SPEC.md 4.39).</summary>
    public required bool CanEdit { get; set; }
}

public sealed class BudgetConfiguration : IEntityTypeConfiguration<Budget>
{
    public void Configure(EntityTypeBuilder<Budget> builder)
    {
        builder.ToTable("Budgets");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Name).HasMaxLength(Budget.MaxNameLength).IsRequired();
        builder.Property(b => b.NormalisedName).HasMaxLength(Budget.MaxNameLength).IsRequired();
        builder.Property(b => b.WeekCountWeekday).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(b => b.NormalisedName).IsUnique();
        builder.Property(b => b.ImportSource).HasMaxLength(Budget.ImportSourceLength);
        builder.Property(b => b.ImportSourceId).HasMaxLength(Accounts.FieldLimits.ExternalId);
    }
}

public sealed class BudgetAccessConfiguration : IEntityTypeConfiguration<BudgetAccess>
{
    public void Configure(EntityTypeBuilder<BudgetAccess> builder)
    {
        builder.ToTable("BudgetAccess");
        builder.HasKey(a => a.Id);
        builder.HasIndex(a => new { a.UserId, a.BudgetId }).IsUnique();
        builder.HasIndex(a => a.BudgetId);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Budget>().WithMany().HasForeignKey(a => a.BudgetId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class InviteBudgetConfiguration : IEntityTypeConfiguration<InviteBudget>
{
    public void Configure(EntityTypeBuilder<InviteBudget> builder)
    {
        builder.ToTable("InviteBudgets");
        builder.HasKey(a => a.Id);
        builder.HasIndex(a => new { a.InviteId, a.BudgetId }).IsUnique();
        builder.HasIndex(a => a.BudgetId);
        builder.HasOne<Invite>().WithMany().HasForeignKey(a => a.InviteId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Budget>().WithMany().HasForeignKey(a => a.BudgetId).OnDelete(DeleteBehavior.Cascade);
    }
}
