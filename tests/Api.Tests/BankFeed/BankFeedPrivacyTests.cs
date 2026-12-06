using System.Net;
using System.Text.RegularExpressions;
using Budgeting.Api.BankFeed;
using static Budgeting.Api.Tests.BankFeed.BankFeedApp;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// <c>GET</c> and <c>HEAD /privacy</c> (docs/PLAN-next.md): anonymous, a 404 of its own (never the web client) until both
/// operator fields are set, then the instance's own notice in the owner-approved words of <c>mockups/privacy.html</c>, with
/// the operator and the app's display name filled in and every value HTML-encoded.
/// </summary>
public class BankFeedPrivacyTests
{
    private const string Csp = "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    private static async Task AssertOwn404Async(HttpClient client)
    {
        var get = await client.GetAsync("/privacy");
        var body = await get.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.DoesNotContain(WebClientMarker, body);
        Assert.Equal("application/problem+json", get.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-store", get.Headers.CacheControl?.ToString());

        var head = await Head(client, "/privacy");
        Assert.Equal(HttpStatusCode.NotFound, head.StatusCode);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        Assert.Equal("no-store", head.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Before_set_up_privacy_answers_its_own_404_to_GET_and_HEAD_not_the_web_client()
    {
        await using var app = Start(testAuth: false);
        var client = app.Client();
        // The web root is real: a path no route takes gets the web client.
        Assert.Contains(WebClientMarker, await client.GetStringAsync("/somewhere-else"));
        Assert.Contains(WebClientMarker, await client.GetStringAsync("/privacy-not"));

        await AssertOwn404Async(client);
    }

    [Theory]
    [InlineData("Alex Example", null)]
    [InlineData(null, "alex@example.net")]
    public async Task Privacy_with_only_one_operator_field_stored_is_404(string? name, string? contact)
    {
        await using var app = Start(testAuth: false);
        await app.SetOperatorAsync(name, contact);

        await AssertOwn404Async(app.Client());
    }

    [Fact]
    public async Task Once_both_fields_are_set_an_anonymous_GET_and_HEAD_get_the_notice_with_its_headers()
    {
        await using var app = Start(testAuth: false);
        await app.SetOperatorAsync("Alex Example", "alex@example.net");
        var client = app.Client();

        var get = await client.GetAsync("/privacy");
        var body = await get.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal("text/html; charset=utf-8", get.Content.Headers.ContentType?.ToString());
        Assert.Equal(Csp, string.Join(", ", get.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", string.Join(", ", get.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-store", get.Headers.CacheControl?.ToString());
        Assert.Contains("Alex Example", body);
        Assert.DoesNotContain(WebClientMarker, body);
        Assert.DoesNotContain("<script", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<style>", body);

        var head = await Head(client, "/privacy");
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        Assert.Equal("text/html; charset=utf-8", head.Content.Headers.ContentType?.ToString());
        Assert.Equal(Csp, string.Join(", ", head.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", string.Join(", ", head.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-store", head.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Every_value_placed_in_the_notice_is_encoded()
    {
        await using var app = Start(testAuth: false, settings: [("APP_NAME", "Jar <i>\"&'")]);
        await app.SetOperatorAsync("Alex <script>alert(\"x\")</script> & 'Co'", "o'brien+x@example.net");

        var body = await app.Client().GetStringAsync("/privacy");

        Assert.DoesNotContain("<script", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<i>", body);
        Assert.Contains("&lt;script&gt;", body);
        var href = Regex.Match(body, "href=\"(?<h>mailto:[^\"]*)\"").Groups["h"].Value;
        Assert.Equal("mailto:o%27brien%2Bx@example.net", WebUtility.HtmlDecode(href));
        var blocks = Blocks(body);
        Assert.Contains("Alex <script>alert(\"x\")</script> & 'Co', o'brien+x@example.net. Ask here about anything in this notice, or to see, correct or delete your information.", blocks);
        Assert.Contains("This instance of Jar <i>\"&' · Last changed 6 December 2026", blocks);
    }

    [Fact]
    public async Task The_notice_says_the_owner_approved_words_section_by_section_with_the_app_name_and_operator_filled_in()
    {
        await using var app = Start(testAuth: false, settings: [("APP_NAME", "Penny Jar")]);
        await app.SetOperatorAsync("Sam Sample", "sam@example.org");

        var body = await app.Client().GetStringAsync("/privacy");

        Assert.Equal("Privacy notice · Penny Jar", Text(Regex.Match(body, "<title>(?<t>.*?)</title>", RegexOptions.Singleline).Groups["t"].Value));
        Assert.DoesNotContain("Dosh", body);
        Assert.Equal("mailto:sam@example.org", WebUtility.HtmlDecode(Regex.Match(body, "href=\"(?<h>mailto:[^\"]*)\"").Groups["h"].Value));
        Assert.Contains("href=\"https://www.oaic.gov.au\"", body);

        string[] expected =
        [
            "h1|Privacy notice",
            "p|This instance of Penny Jar · Last changed 6 December 2026",
            "p|This is a private, self-hosted copy of Penny Jar, a household budgeting app. It is run by Sam Sample for their own household. This notice explains what happens to bank information that reaches it.",

            "h2|Who to contact",
            "p|Sam Sample, sam@example.org. Ask here about anything in this notice, or to see, correct or delete your information.",

            "h2|What is collected",
            "p|If you choose to connect a bank account, this instance receives that account's name, type, balance and transactions (date, amount, description and the bank's reference for each).",
            "p|It receives this only through openfeed, an accredited Consumer Data Right recipient, after you give consent at openfeed and at your bank. Your bank sign-in details are never given to this instance or to the person who runs it.",

            "h2|Why",
            "p|Only to show and budget your household's money in this instance. It is not used for anything else.",

            "h2|Where it is kept, and who sees it",
            "li|It is stored in this instance's own database, on equipment the person above runs.",
            "li|Only people that person has given access to this budget can see it.",
            "li|It is never sold, never shared with anyone else, and never used for advertising.",
            "li|This instance sends it nowhere else, in Australia or overseas. Copies in this instance's backups are kept the same way.",
            "li|openfeed keeps its own copy, under its own privacy policy and the Consumer Data Right rules.",

            "h2|Which law applies",
            "p|Once your information reaches this instance it is handled under the Privacy Act 1988 and the Australian Privacy Principles, not the Consumer Data Right rules.",

            "h2|Stopping, seeing, correcting or deleting",
            "li|You can withdraw consent at any time, at openfeed or at your bank. No new information arrives after that.",
            "li|What is already here stays until it is deleted. Withdrawing consent does not remove it.",
            "li|To see or correct what is held, or to have it deleted, contact the person above. Deleting the budget removes everything in it.",

            "h2|If something goes wrong",
            "p|If your information is accessed without permission, the person above will tell you and openfeed as soon as possible, and will notify the Office of the Australian Information Commissioner where the law requires it.",

            "h2|Complaints",
            "p|To complain about how your information is handled, contact the person above. If you are not satisfied with the answer, you can complain to the Office of the Australian Information Commissioner at oaic.gov.au.",
        ];
        var actual = TaggedBlocks(body);
        for (var i = 0; i < Math.Min(expected.Length, actual.Count); i++)
            Assert.True(expected[i] == actual[i], $"Block {i} differs.\nExpected: {expected[i]}\nActual:   {actual[i]}");
        Assert.Equal(expected.Length, actual.Count);
    }

    [Fact]
    public async Task The_notice_is_read_from_the_database_on_every_hit()
    {
        await using var app = Start(testAuth: false);
        var client = app.Client();
        await app.SetOperatorAsync("Alex Example", "alex@example.net");
        Assert.Contains("Alex Example", await client.GetStringAsync("/privacy"));

        await app.SetOperatorAsync("Robin Sample", "robin@example.net");
        Assert.Contains("Robin Sample", await client.GetStringAsync("/privacy"));

        await app.SetOperatorAsync(null, null);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/privacy")).StatusCode);
    }

    [Fact]
    public async Task Each_hit_on_the_notice_makes_one_query()
    {
        await using var app = Start(testAuth: false);
        await app.SetOperatorAsync("Alex Example", "alex@example.net");
        var client = app.Client();
        await client.GetStringAsync("/privacy"); // warm up

        app.Queries.Start();
        for (var i = 0; i < 3; i++) await client.GetStringAsync("/privacy");
        app.Queries.On = false;

        Assert.Equal(3, app.Queries.Count);
    }

    private static string Text(string html) =>
        Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", "")), "\\s+", " ").Trim();

    /// <summary>Every heading, paragraph and list item inside <c>main</c>, as "tag|visible text".</summary>
    private static List<string> TaggedBlocks(string body)
    {
        var main = Regex.Match(body, "<main>(?<m>.*)</main>", RegexOptions.Singleline).Groups["m"].Value;
        return Regex.Matches(main, "<(?<tag>h1|h2|p|li)\\b[^>]*>(?<inner>.*?)</\\k<tag>>", RegexOptions.Singleline)
            .Select(m => $"{m.Groups["tag"].Value}|{Text(m.Groups["inner"].Value)}").ToList();
    }

    private static List<string> Blocks(string body) => TaggedBlocks(body).Select(b => b[(b.IndexOf('|') + 1)..]).ToList();
}
