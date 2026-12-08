using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Payees;

/// <summary>How a rule's text is compared with the name a bank sends (docs/SPEC.md 4.12, "Payee rules").</summary>
public enum PayeeRuleKind
{
    /// <summary>The text is the whole name.</summary>
    Equals,

    /// <summary>The text is found somewhere in the name.</summary>
    Contains,
}

/// <summary>
/// A payee rule (docs/SPEC.md 4.12, "Payee rules"): turns the name a bank sends into a payee here. Budget data. Which rule wins
/// is decided only by <see cref="PayeeRules.Match"/>. A rule applies only to bank feed rows as they arrive
/// (<c>IngestService.AddFedAsync</c>) and to rows still waiting for approval when a rule is added or changed
/// (<see cref="PayeeService"/>); HTTP ingest, the YNAB importer and approved rows are never touched by one.
/// </summary>
public sealed class PayeeRule : IBudgetOwned, IRevisioned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public PayeeRuleKind Kind { get; set; }

    /// <summary>The text as shown, cleaned as a payee name is (<see cref="PayeeDirectory.Clean"/>).</summary>
    public required string Text { get; set; }

    /// <summary><see cref="Text"/> as <see cref="Payee.Normalise"/> gives it: what matching compares, case and spacing ignored.</summary>
    public required string NormalisedText { get; set; }

    /// <summary>
    /// The payee a matching name becomes. The foreign key is Restrict: a rule keeps its payee used, so every path that removes a
    /// payee removes or re-points its rules first, and a delete or merge racing a new rule fails rather than taking the rule.
    /// </summary>
    public Guid PayeeId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// A concurrency token the save override raises on every change (<see cref="IRevisioned"/>): every writer that read the rule
    /// (a change or delete in the Payees window, the automatic rule's replace, undo and redo) writes with the revision it read,
    /// and a clash is a 409.
    /// </summary>
    public int Revision { get; set; }
}

public sealed class PayeeRuleConfiguration : IEntityTypeConfiguration<PayeeRule>
{
    /// <summary>One rule per kind and text within a budget (named, so the budget's own convention index is kept beside it).</summary>
    public const string KindAndTextIndex = "IX_PayeeRules_BudgetId_Kind_NormalisedText";

    public void Configure(EntityTypeBuilder<PayeeRule> builder)
    {
        builder.ToTable("PayeeRules");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Kind).HasConversion(new StoredWordConverter<PayeeRuleKind>()).HasMaxLength(20);
        builder.Property(r => r.Text).HasMaxLength(200);
        builder.Property(r => r.NormalisedText).HasMaxLength(200);
        builder.HasIndex(r => new { r.BudgetId, r.Kind, r.NormalisedText }, KindAndTextIndex).IsUnique();
        builder.HasIndex(r => r.PayeeId);
        builder.Property(r => r.Revision).IsConcurrencyToken();
        builder.HasOne<Payee>().WithMany().HasForeignKey(r => r.PayeeId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>The one rule for which payee rule wins (docs/SPEC.md 4.12, "Payee rules").</summary>
public static class PayeeRules
{
    /// <summary>
    /// The rule that decides the payee for <paramref name="name"/>, a name a bank sent: an <see cref="PayeeRuleKind.Equals"/> rule
    /// whose text is the whole name, else the <see cref="PayeeRuleKind.Contains"/> rule with the longest text found in the name,
    /// ties broken by text then id; null when none matches. Compared on the normalised forms (<see cref="Payee.Normalise"/>), so
    /// case and white space are ignored. Pure: reads nothing but its arguments.
    /// </summary>
    public static PayeeRule? Match(string name, IEnumerable<PayeeRule> rules)
    {
        var key = Payee.Normalise(name);
        if (key.Length == 0) return null;
        PayeeRule? best = null;
        foreach (var rule in rules)
        {
            var text = Payee.Normalise(rule.NormalisedText);
            if (text.Length == 0) continue;
            var matches = rule.Kind switch
            {
                PayeeRuleKind.Equals => text == key,
                PayeeRuleKind.Contains => key.Contains(text, StringComparison.Ordinal),
                _ => false,
            };
            if (matches && (best is null || Beats(rule, text, best))) best = rule;
        }
        return best;
    }

    /// <summary>Whether a matching rule beats the best so far: equals first, then the longer text, then the text, then the id.</summary>
    private static bool Beats(PayeeRule rule, string text, PayeeRule best)
    {
        if (rule.Kind != best.Kind) return rule.Kind == PayeeRuleKind.Equals;
        var bestText = Payee.Normalise(best.NormalisedText);
        if (text.Length != bestText.Length) return text.Length > bestText.Length;
        var byText = string.CompareOrdinal(text, bestText);
        return byText != 0 ? byText < 0 : rule.Id.CompareTo(best.Id) < 0;
    }
}
