using Budgeting.Api.Payees;

namespace Budgeting.Api.Tests.Payees;

/// <summary>Which payee rule wins (docs/SPEC.md 4.12, "Payee rules"): <see cref="PayeeRules.Match"/>, one pure function. Names are invented.</summary>
public class PayeeRulesMatchTests
{
    private static PayeeRule Rule(PayeeRuleKind kind, string text, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(), Kind = kind, Text = text, NormalisedText = Payee.Normalise(text), PayeeId = Guid.NewGuid(),
    };

    [Fact]
    public void No_rules_means_no_rule()
    {
        Assert.Null(PayeeRules.Match("INVENTED MART 5434", []));
    }

    [Fact]
    public void A_name_no_rule_matches_has_no_rule()
    {
        Assert.Null(PayeeRules.Match("INVENTED MART 5434", [Rule(PayeeRuleKind.Equals, "Invented Mart"), Rule(PayeeRuleKind.Contains, "Bakery")]));
    }

    [Fact]
    public void An_equals_rule_matches_only_the_whole_name()
    {
        var rule = Rule(PayeeRuleKind.Equals, "Invented Mart");
        Assert.Same(rule, PayeeRules.Match("INVENTED MART", [rule]));
        Assert.Null(PayeeRules.Match("INVENTED MART 5434", [rule]));
    }

    [Fact]
    public void A_contains_rule_matches_text_anywhere_in_the_name()
    {
        var rule = Rule(PayeeRuleKind.Contains, "mart");
        Assert.Same(rule, PayeeRules.Match("INVENTED MART 5434 NOWHERE", [rule]));
        Assert.Same(rule, PayeeRules.Match("MART", [rule]));
    }

    [Fact]
    public void Case_and_runs_of_white_space_are_ignored()
    {
        var equals = Rule(PayeeRuleKind.Equals, "invented   mart");
        var contains = Rule(PayeeRuleKind.Contains, "Mart  5434");
        Assert.Same(equals, PayeeRules.Match("  Invented Mart ", [equals]));
        Assert.Same(contains, PayeeRules.Match("INVENTED MART    5434 NOWHERE", [contains]));
    }

    [Fact]
    public void An_equals_rule_beats_a_contains_rule_even_a_longer_one()
    {
        var equals = Rule(PayeeRuleKind.Equals, "Invented Mart");
        var contains = Rule(PayeeRuleKind.Contains, "Invented Mart");
        Assert.Same(equals, PayeeRules.Match("INVENTED MART", [contains, equals]));
        Assert.Same(equals, PayeeRules.Match("INVENTED MART", [equals, contains]));
    }

    [Fact]
    public void The_longest_contains_text_wins()
    {
        var shorter = Rule(PayeeRuleKind.Contains, "Mart");
        var longer = Rule(PayeeRuleKind.Contains, "Invented Mart");
        Assert.Same(longer, PayeeRules.Match("INVENTED MART 5434", [shorter, longer]));
        Assert.Same(longer, PayeeRules.Match("INVENTED MART 5434", [longer, shorter]));
    }

    [Fact]
    public void Contains_texts_of_one_length_are_settled_by_text_then_id()
    {
        var b = Rule(PayeeRuleKind.Contains, "MART B");
        var a = Rule(PayeeRuleKind.Contains, "MART A");
        Assert.Same(a, PayeeRules.Match("MART A MART B", [b, a]));
        Assert.Same(a, PayeeRules.Match("MART A MART B", [a, b]));

        // The same text twice cannot be stored (one rule per kind and text), but the function still answers one way.
        var low = Rule(PayeeRuleKind.Contains, "MART", Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var high = Rule(PayeeRuleKind.Contains, "MART", Guid.Parse("00000000-0000-0000-0000-000000000002"));
        Assert.Same(low, PayeeRules.Match("INVENTED MART", [high, low]));
        Assert.Same(low, PayeeRules.Match("INVENTED MART", [low, high]));
    }

    [Fact]
    public void An_empty_name_matches_nothing()
    {
        Assert.Null(PayeeRules.Match("   ", [Rule(PayeeRuleKind.Contains, "Mart"), Rule(PayeeRuleKind.Equals, "Mart")]));
    }
}
