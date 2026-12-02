using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Import;

namespace Budgeting.Api.Tests.Logging;

/// <summary>
/// What is never logged, at any level (docs/SPEC.md 6.1): amounts, payee names, memos, account, category and budget names,
/// tokens, passwords, secrets, cookies, bodies, query strings and the username of a failed sign-in. Drives a broad set of
/// requests carrying distinctive text at debug, and looks for that text in every line, value and exception.
/// </summary>
public class LogPrivacyTests
{
    private static readonly string[] Distinctive =
    [
        "Marmalade Vault", "Quokka Fund", "Zanzibar Pickle", "remember the axolotl", "98765", "987.65", "Bilby Household",
        "wrong.quibble", "quibble-password", "secret-query-value", "Numbat Parlour", "Wombat Treasury", "Platypus Pantry",
        "Bandicoot Bakery", "dugong memo", "77123", "771.23", "invented-test-token", "dugong-cookie",
    ];

    private static void AssertNoneIn(string text)
    {
        var found = Distinctive.Where(d => text.Contains(d, StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(found.Count == 0, "Logged: " + string.Join(", ", found));
    }

    [Theory]
    [InlineData("debug")]
    [InlineData("trace")]
    public async Task Budget_work_at_debug_or_trace_logs_no_names_amounts_memos_bodies_or_query_strings(string level)
    {
        using var app = new LoggedApp(true, ("LOG_LEVEL", level));
        var client = app.Client();
        client.DefaultRequestHeaders.Add("Cookie", "other=dugong-cookie");
        var api = new TestApi(client);

        var account = await api.CreateAccount("Marmalade Vault", openingCents: 98765);
        var category = await api.NewCategory("Quokka Fund");
        await api.CreateTransaction(new { accountId = account, date = "2026-11-12", amountCents = -98765, payeeName = "Zanzibar Pickle", categoryId = category, memo = "remember the axolotl" });
        await api.Get($"/api/accounts/{account}/transactions?search=secret-query-value");
        // Refused: a transaction with no category, and a duplicate account name.
        var refused = await api.Post("/api/transactions", new { accountId = account, date = "2026-11-12", amountCents = -98765, payeeName = "Zanzibar Pickle", memo = "remember the axolotl" });
        Assert.False(refused.IsSuccessStatusCode);
        var budget = await client.PostAsJsonAsync("/api/budgets", new { name = "Bilby Household" });
        Assert.Equal(HttpStatusCode.Created, budget.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/budgets", new { name = "Bilby Household" })).StatusCode);
        var missing = await client.GetAsync($"/api/budgets/{Guid.NewGuid()}/accounts?name=secret-query-value");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        // A query value that will not bind: the framework's own words about it name the value.
        var unbound = await api.GetResponse($"/api/categories/{category}/transactions?limit=secret-query-value");
        Assert.Equal(HttpStatusCode.BadRequest, unbound.StatusCode);
        // Control characters and line separators in the path stay escaped on one line.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/x%1B[31mred%E2%80%A8more")).StatusCode);

        Assert.Contains(app.Logs.Records, r => r.Text.StartsWith("Request refused", StringComparison.Ordinal));
        Assert.Contains(app.Logs.Records, r => r.Category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)); // debug really is on
        AssertNoneIn(app.Logs.Everything);
        AssertPlainLines(app.Logs);
    }

    [Fact]
    public async Task A_body_whose_choice_will_not_bind_logs_neither_the_value_nor_the_readers_words_at_trace()
    {
        using var app = new LoggedApp(true, ("LOG_LEVEL", "trace"));
        var api = new TestApi(app.Client());
        var category = await api.NewCategory("Quokka Fund");
        foreach (var json in new[] { "{\"kind\":\"Numbat Parlour\",\"amountCents\":98765}", "{\"kind\":77123,\"amountCents\":98765}" })
        {
            var refused = await api.Send(HttpMethod.Put, $"/api/categories/{category}/need", json);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        Assert.Contains(app.Logs.Records, r => r.Text.StartsWith("Request refused", StringComparison.Ordinal));
        AssertNoneIn(app.Logs.Everything);
        AssertPlainLines(app.Logs);
    }

    /// <summary>No rendering carries a raw control character or line separator; a JSON line is one physical line.</summary>
    internal static void AssertPlainLines(RecordingLogs logs)
    {
        static bool Raw(char c) => c is '\u2028' or '\u2029' or '\u0085' || (char.IsControl(c) && c is not '\n' and not '\r');
        foreach (var r in logs.Records)
        {
            Assert.False(r.Formatted.Any(Raw), r.Formatted);
            Assert.False(r.Json.Any(Raw), r.Json);
            Assert.Single(r.Json.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
            Assert.All(r.Formatted.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Skip(1), l => Assert.StartsWith("    ", l));
        }
    }

    [Theory]
    [InlineData("debug")]
    [InlineData("trace")]
    public async Task Sign_ins_at_debug_or_trace_log_no_username_password_or_cookie(string level)
    {
        using var app = new LoggedApp(false, ("LOG_LEVEL", level));
        var client = app.Client(cookies: true);
        await AuthTestKit.SetUpAdminAsync(client);
        await AuthTestKit.CreateUserAsync(client, "numbat.parlour", "quibble-password-ok");
        var settings = await client.PutAsJsonAsync("/api/auth/settings", new { currentPassword = AuthTestKit.AdminPassword, oidc = new { label = "Sign in here" } });
        Assert.True(settings.IsSuccessStatusCode, await settings.Content.ReadAsStringAsync());
        Assert.Contains(app.Logs.Records, r => r.Text.StartsWith("Sign-in settings changed", StringComparison.Ordinal));
        await client.PostAsync("/api/auth/logout", null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthTestKit.Login(client, "wrong.quibble", "quibble-password-bad")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await AuthTestKit.Login(client, "numbat.parlour", "quibble-password-ok")).StatusCode);
        await client.GetAsync("/api/auth/me?x=secret-query-value");
        // The sign-in hardening events (docs/SPEC.md 4.1d): sign out everywhere, with a forwarded header the app ignores.
        var everywhere = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout/everywhere");
        everywhere.Headers.Add("X-Forwarded-Host", "Numbat Parlour");
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(everywhere)).StatusCode);

        Assert.Contains(app.Logs.Records, r => r.Text.StartsWith("Password sign-in failed", StringComparison.Ordinal));
        Assert.Contains(app.Logs.Records, r => r.Text.StartsWith("Signed out everywhere", StringComparison.Ordinal));
        AssertNoneIn(app.Logs.Everything);
        Assert.DoesNotContain(AuthTestKit.AdminPassword, app.Logs.Everything, StringComparison.Ordinal);
        Assert.DoesNotContain(AuthTestKit.AdminUsername, app.Logs.Everything, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_import_logs_no_token_or_imported_names_amounts_or_memos_even_at_trace()
    {
        using var app = new ImportApp();
        var x = new ExportBuilder();
        var cash = x.Account("Wombat Treasury", id: "acct-wombat");
        var group = x.Group("Pantry things");
        var pantry = x.Category(group, "Platypus Pantry", id: "cat-platypus");
        x.Tx(cash, 100_000, "2026-11-01", payee: "Starting Balance", categoryId: x.Internals().Inflow);
        x.Tx(cash, -77_123, "2026-11-03", payee: "Bandicoot Bakery", categoryId: pantry, memo: "dugong memo");
        app.X = x;

        var preview = await app.PreviewOk();
        await app.Api.Ok(app.Apply(preview.Str("planHash")!));
        x.Tx(cash, -77_123, "1800-01-01", payee: "Bandicoot Bakery", memo: "dugong memo");
        Assert.Equal(HttpStatusCode.Conflict, (await app.Preview()).StatusCode); // stopped, naming the row
        x.Transactions.RemoveAt(x.Transactions.Count - 1);
        Assert.NotEmpty(app.Logs.Lines);
        AssertNoneIn(app.Logs.All); // every category at trace, each exception's full text included

        // The importer failing with data in its exception: the framework hands that exception to every provider, so from
        // here only what the app's formatters write is checked.
        app.Thrower.Armed = true;
        app.Thrower.Exception = new InvalidOperationException("Wombat Treasury failed at 771.23");
        x.Set(x.Transactions.Last().Id!, "Memo", "dugong memo again");
        var again = await app.PreviewOk();
        Assert.Equal(HttpStatusCode.InternalServerError, (await app.Apply(again.Str("planHash")!)).StatusCode);

        Assert.Contains(app.Records.Records, r => r.Exception is not null || r.Text.Contains("import failed", StringComparison.OrdinalIgnoreCase));
        AssertNoneIn(app.Records.Everything);
    }
}
