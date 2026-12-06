using Budgeting.Api.BankFeed;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// The operator rule (docs/SPEC.md 4.17, <c>PUT /api/bank-feed/operator</c>) as a pure table, on the values as sent: a missing
/// value is refused, both empty (after trimming) clears, otherwise both are needed, the name is 1 to 100 characters with no
/// control or format characters, and the contact is an email address of at most 254 characters with neither. The HTTP
/// shape of a refusal is tested once, in <c>BankFeedAdminTests</c>.
/// </summary>
public class OperatorRuleTests
{
    private const string Missing = "Send both the name and the contact email. To clear them, send both empty.";
    private const string BothOrNeither = "Fill in both the name and the contact email, or clear both.";
    private const string NameTooLong = "Use a name of at most 100 characters.";
    private const string NameCharacters = "The name cannot hold control or formatting characters.";
    private const string ContactTooLong = "Use a contact email of at most 254 characters.";
    private const string ContactShape = "The contact must be an email address, such as alex@example.net.";

    public static TheoryData<string?, string?, string?> Cases() => new()
    {
        // Missing values: never read as a clear.
        { null, null, Missing },
        { "Alex Example", null, Missing },
        { null, "alex@example.net", Missing },
        { null, "", Missing },
        // Clearing: two explicit empty values, trimmed.
        { "", "", null },
        { "  ", " \t", null },
        // Both or neither.
        { "Alex Example", "", BothOrNeither },
        { "", "alex@example.net", BothOrNeither },
        { "Alex Example", "   ", BothOrNeither },
        // Name.
        { "N", "a@b.c", null },
        { new string('N', 100), "alex@example.net", null },
        { "  " + new string('N', 100) + "  ", "alex@example.net", null },
        { new string('a', 101), "alex@example.net", NameTooLong },
        { "Alex\u0007Example", "alex@example.net", NameCharacters },
        { "Alex\u202EExample", "alex@example.net", NameCharacters },
        { "Alex\u200BExample", "alex@example.net", NameCharacters },
        { "Zoë O'Brien-Ngata", "alex@example.net", null },
        // Contact.
        { "Alex Example", new string('a', 250) + "@b.c", null },
        { "Alex Example", new string('a', 243) + "@example.net", ContactTooLong },
        { "Alex Example", "not-an-email", ContactShape },
        { "Alex Example", "alex@example", ContactShape },
        { "Alex Example", "alex@example.", ContactShape },
        { "Alex Example", "alex@.net", ContactShape },
        { "Alex Example", "alex@@example.net", ContactShape },
        { "Alex Example", "a@b@example.net", ContactShape },
        { "Alex Example", "alex ex@example.net", ContactShape },
        { "Alex Example", "@example.net", ContactShape },
        { "Alex Example", "alex@", ContactShape },
        { "Alex Example", "alex@example.net\u0001", ContactShape },
        { "Alex Example", "alex\u202E@example.net", ContactShape },
        { "Alex Example", "alex@exa\u200Bmple.net", ContactShape },
        { "Alex Example", "o'brien+x@example.net", null },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_operator_rule_refuses_with_plain_words_or_accepts(string? name, string? contact, string? expected) =>
        Assert.Equal(expected, BankFeedEndpoints.OperatorRefusal(name, contact));

    [Fact]
    public void No_refusal_names_a_field_of_the_request()
    {
        foreach (var words in new[] { Missing, BothOrNeither, NameTooLong, NameCharacters, ContactTooLong, ContactShape })
        {
            Assert.DoesNotContain("operatorName", words, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("operatorContact", words, StringComparison.OrdinalIgnoreCase);
        }
    }
}
