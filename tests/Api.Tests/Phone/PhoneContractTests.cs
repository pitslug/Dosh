using System.Globalization;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Budgeting.Api.About;
using Budgeting.Api.Accounts;
using Budgeting.Api.Auth;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Phone;

/// <summary>
/// The server keeps what an installed phone app relies on (docs/SPEC.md 4.41): each request it makes is accepted, and each
/// answer holds the fields it reads, of the types it reads. A failure here is a phone app that breaks when its server is
/// updated: keep the field or the request, or ask the owner to raise <c>AppVersion.OldestPhoneApp</c>.
/// </summary>
public sealed class PhoneContractTests
{
    private static readonly string[] SignIn = ["GET /auth/config", "GET /auth/me", "GET /auth/oidc/start", "POST /auth/login", "POST /auth/logout", "POST /auth/app/session"];

    /// <summary>Asked of a server that checks for updates, which the other tests' host does not.</summary>
    private const string Check = "POST /update/check", Version = "GET /version";

    private static FixedDateApp App() =>
        // A clock that moves on every read keeps the undo steps in the order they were made. A field the server does not know is
        // refused here, though it is ignored for real: a 2xx alone would not show that a renamed field saves nothing any more.
        new(new SteppingClock(new DateTimeOffset(2026, 12, 10, 2, 0, 0, TimeSpan.Zero)),
            s => s.ConfigureHttpJsonOptions(o => o.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow));

    [Fact]
    public async Task Every_listed_request_is_accepted_and_its_answer_holds_every_field_the_app_reads()
    {
        var contract = PhoneContract.Read();
        using var app = App();
        var data = await SeedAsync(app);
        var calls = contract.Calls.Where(c => !SignIn.Contains(c.Name) && c.Name is not (Check or Version)).ToList();
        var wrong = new List<string>();

        foreach (var call in calls)
        foreach (var query in call.Queries)
        foreach (var body in call.Bodies)
        {
            var (status, text) = await SendAsync(app.Api, data, call, query, body);
            if (status is < 200 or > 299) wrong.Add($"{call.Name}{query} {body} was refused: {status} {text}");
            else if (text.Length > 0) wrong.AddRange(contract.Wrong(call, JsonDocument.Parse(text).RootElement));
        }

        // Naming a bank row's payee makes a rule, and making one a card payment teaches its payee that; the answer tells either.
        var edit = calls.Single(c => c.Method == "PATCH");
        wrong.AddRange(contract.Wrong(edit, await app.Api.Ok(app.Api.Patch($"/api/transactions/{await FromTheBankAsync(app, data, "EFTPOS 0417 CORNER")}", new { payeeName = "Corner Store" }))));
        wrong.AddRange(contract.Wrong(edit, await app.Api.Ok(app.Api.Patch($"/api/transactions/{await FromTheBankAsync(app, data, "CARD PAYMENT 0417")}", new { transferAccountId = data.Card }))));

        AssertNone(wrong.Concat(contract.NeverSent(calls)));
    }

    /// <summary>What the test above rests on: here, unlike for real, a field the server does not know is refused in every body.</summary>
    [Fact]
    public async Task A_field_the_server_does_not_know_is_refused_in_these_tests()
    {
        var contract = PhoneContract.Read();
        using var app = App();
        var data = await SeedAsync(app);

        foreach (var call in contract.Calls.Where(c => !SignIn.Contains(c.Name) && c.Name is not (Check or Version) && c.Bodies[0].Length > 0))
        {
            var body = call.Bodies[0] == "{}" ? "{\"noSuchField\":1}" : call.Bodies[0][..^1] + ",\"noSuchField\":1}";
            Assert.True((await SendAsync(app.Api, data, call, call.Queries[0], body)).Status == 400, call.Name + " took a field it does not know");
        }
    }

    /// <summary>The server ignores a query it does not know, so each listed one is sent with nonsense in it: a read must answer differently, and a write refuse.</summary>
    [Fact]
    public async Task Every_listed_query_is_one_the_server_reads()
    {
        var contract = PhoneContract.Read();
        using var app = App();
        var data = await SeedAsync(app);
        await WaitingAsync(app.Api, data); // for a search among those that wait to find
        var ignored = new List<string>();

        foreach (var call in contract.Calls.Where(c => !SignIn.Contains(c.Name) && c.Name is not (Check or Version)))
        foreach (var query in call.Queries.Where(q => q.Length > 0))
        foreach (var name in query[1..].Split('&').Select(q => q.Split('=')[0]))
        {
            var nonsense = "?" + string.Join('&', query[1..].Split('&').Select(q => q.Split('=')[0] == name ? name + "=no-such-thing" : q));
            var changed = await SendAsync(app.Api, data, call, nonsense, call.Bodies[0], fresh: false);
            // A write's answer differs from one time to the next whatever it reads, so only a refusal shows that it read the query.
            var read = call.Method == "GET" ? changed != await SendAsync(app.Api, data, call, query, call.Bodies[0], fresh: false) : changed.Status == 400;
            if (!read) ignored.Add($"{call.Name}: {name} is not read");
        }

        AssertNone(ignored);
    }

    /// <summary>
    /// The list allows for everything the server's own types can send. A field that may be null and is listed as never null could
    /// not be put right once an app is released with it, since widening a type counts as breaking that app.
    /// </summary>
    [Fact]
    public void Every_listed_field_allows_for_all_the_servers_own_type_can_send()
    {
        var contract = PhoneContract.Read();
        using var app = App();
        static string Shape(string path) => Regex.Replace(path, "{[^}]*}", "{}").TrimEnd('/');
        var types = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (Key: m + " " + Shape(e.RoutePattern.RawText!), Returns: e.Metadata.GetMetadata<MethodInfo>()?.ReturnType)))
            .ToLookup(e => e.Key, e => e.Returns);
        var wrong = new List<string>();

        foreach (var call in contract.Calls.Where(c => c.Answer.Count > 0))
        {
            var found = types[call.Method + " " + Shape(call.Path)].ToList();
            if (found.Count != 1 || found[0] is not { } returns) { wrong.Add($"{call.Name} is answered by {found.Count} handlers"); continue; }
            if (returns.IsGenericType && returns.GetGenericTypeDefinition() == typeof(Task<>)) returns = returns.GetGenericArguments()[0];
            // Every answer the app reads comes from a handler that says its type, so none goes unjudged.
            if (call.Name == "GET /auth/me") returns = typeof(AuthEndpoints.MeResponse); // it may answer 401 instead, so its handler says only IResult
            if (call.Name == Check) returns = typeof(CheckAnswer); // 202, or 409 in words
            if (typeof(IResult).IsAssignableFrom(returns)) wrong.Add($"{call.Name} does not say what it answers");
            else wrong.AddRange(PhoneContract.Narrower(call, returns));
        }

        AssertNone(wrong);
    }

    [Fact]
    public async Task Both_ways_of_signing_in_work_as_listed()
    {
        var contract = PhoneContract.Read();
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc([]));
        await AuthApp.SetUpAdminAsync(app.Client());
        await SessionKit.AddUserAsync(app, "phone.person", "phone-subject");
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        PhoneContract.Call Listed(string name) => contract.Calls.Single(c => c.Name == name);
        var wrong = new List<string>();

        async Task<HttpResponseMessage> SendAsync(HttpClient phone, string name, params (string Is, string For)[] fill)
        {
            var call = Listed(name);
            var body = fill.Aggregate(Assert.Single(call.Bodies), (b, f) => b.Replace(f.Is, f.For, StringComparison.Ordinal));
            var response = await phone.SendAsync(new HttpRequestMessage(new HttpMethod(call.Method), call.Path) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{name}: {(int)response.StatusCode} {text}");
            if (text.Length > 0) wrong.AddRange(contract.Wrong(call, JsonDocument.Parse(text).RootElement));
            return response;
        }

        var byPassword = app.Client();
        await SendAsync(byPassword, "GET /auth/config");
        await SendAsync(byPassword, "POST /auth/login", ("{username}", AuthTestKit.AdminUsername), ("{password}", AuthTestKit.AdminPassword));
        await SendAsync(byPassword, "GET /auth/me");
        await SendAsync(byPassword, "POST /auth/logout");
        Assert.Equal(HttpStatusCode.Unauthorized, (await byPassword.GetAsync("/api/auth/me")).StatusCode);

        var start = Listed("GET /auth/oidc/start");
        var browser = app.Client();
        var asked = await app.RoundTripAsync(browser, start.Path + Assert.Single(start.Queries).Replace("{challenge}", challenge, StringComparison.Ordinal), "phone-subject");
        // The browser, not the app, says yes on the server's own page (docs/SPEC.md 4.41); the app still gets the code at its address.
        Assert.Equal("/app-sign-in", asked.Headers.Location!.OriginalString);
        var page = await browser.GetStringAsync("/app-sign-in");
        var value = System.Text.RegularExpressions.Regex.Match(page, "name=\"confirm\" value=\"([A-Za-z0-9_-]+)\"").Groups[1].Value;
        var back = await browser.PostAsync("/app-sign-in", new FormUrlEncodedContent([new("confirm", value), new("answer", "continue")]));
        const string address = "io.github.pitslug.dosh://signed-in?code=";
        Assert.StartsWith(address, back.Headers.Location!.OriginalString, StringComparison.Ordinal);
        var bySingleSignOn = app.Client();
        await SendAsync(bySingleSignOn, "POST /auth/app/session", ("{code}", back.Headers.Location!.OriginalString[address.Length..]), ("{verifier}", verifier));
        await SendAsync(bySingleSignOn, "GET /auth/me");

        AssertNone(wrong.Concat(contract.NeverSent(SignIn.Select(Listed))));
    }

    /// <summary>
    /// The second step of signing in (docs/SPEC.md 4.45), which the app sends only to a server that asked for it. The person has
    /// two-step sign-in on, so an answer of 204 shows that the server read the code: without it the same request is refused.
    /// </summary>
    [Fact]
    public async Task A_sign_in_with_a_code_is_taken_as_listed_and_refused_with_the_codes_the_app_knows()
    {
        var contract = PhoneContract.Read();
        var login = contract.Calls.Single(c => c.Name == "POST /auth/login");
        // Nothing else is optional: whatever joins it needs a request of its own here, sent to a server that asks for it.
        Assert.Equal([login.Name], contract.Calls.Where(c => !c.Optional.IsNone).Select(c => c.Name));
        var (app, _, phone, clock) = await SecondFactorKit.StartWithItOnAsync();
        await using var _app = app;
        var refusals = new HashSet<string>();

        // Each from an address of its own, so that the limit by person answers and not the one by address.
        var address = 0;
        async Task<HttpResponseMessage> SendAsync(string body, string code = "")
        {
            var filled = body.Replace("{username}", AuthTestKit.AdminUsername, StringComparison.Ordinal)
                .Replace("{password}", AuthTestKit.AdminPassword, StringComparison.Ordinal).Replace("{code}", code, StringComparison.Ordinal);
            var request = new HttpRequestMessage(HttpMethod.Post, login.Path) { Content = new StringContent(filled, Encoding.UTF8, "application/json") };
            request.Headers.Add("X-Forwarded-For", $"203.0.113.{++address}");
            var response = await InviteKit.Bare(app).SendAsync(request);
            if (!response.IsSuccessStatusCode && JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.TryGetProperty("code", out var why)) refusals.Add(why.GetString()!);
            return response;
        }

        var second = Assert.Single(login.Optional.Bodies);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(Assert.Single(login.Bodies))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(second, phone.Next())).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(second, phone.BackupCodes[0])).StatusCode);
        for (var i = 0; i < 6; i++) await SendAsync(second, phone.Wrong());
        clock.Now += TimeSpan.FromDays(2); // the wrong ones no longer count
        await SecondFactorKit.LoseTheKeysAsync(app);
        await SendAsync(second, phone.Next());

        Assert.Equal(login.Optional.Refusals.Order(StringComparer.Ordinal), refusals.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_check_for_updates_is_asked_for_and_its_outcome_read_as_listed()
    {
        var contract = PhoneContract.Read();
        await using var host = new TestHost();
        host.Settings["UPDATE_CHECK"] = "on";
        var admin = host.CreateClient();
        var (check, version) = (contract.Calls.Single(c => c.Name == Check), contract.Calls.Single(c => c.Name == Version));

        var asked = await admin.PostAsync(check.Path, null);
        Assert.True(asked.IsSuccessStatusCode);
        var since = JsonDocument.Parse(await asked.Content.ReadAsStringAsync()).RootElement;
        var wrong = contract.Wrong(check, since).ToList();
        host.Services.GetRequiredService<UpdateCheckState>().Ended(true);
        var read = JsonDocument.Parse(await (await admin.GetAsync(version.Path)).Content.ReadAsStringAsync()).RootElement;
        wrong.AddRange(contract.Wrong(version, read));

        // What the app waits for: a check that ended at or after its own press.
        Assert.True(read.GetProperty("canCheck").GetBoolean());
        Assert.True(read.GetProperty("lastCheck").GetProperty("at").GetDateTimeOffset() >= since.GetProperty("since").GetDateTimeOffset());
        AssertNone(wrong.Concat(contract.NeverSent([check, version])));
    }

    [Fact]
    public void Every_word_the_app_knows_is_still_one_the_server_uses()
    {
        var enums = new Dictionary<string, Type>
        {
            ["account group"] = typeof(AccountGroup), ["transaction state"] = typeof(TransactionState), ["category kind"] = typeof(CategoryKind),
            ["category status"] = typeof(BudgetStatus), ["need kind"] = typeof(NeedKind),
        };
        var contract = PhoneContract.Read();

        Assert.Equal(enums.Keys.Order(), contract.Words.Keys.Order());
        AssertNone(contract.Words.SelectMany(w => w.Value.Except(Enum.GetNames(enums[w.Key]).Select(JsonNamingPolicy.CamelCase.ConvertName)).Select(x => $"{w.Key}: {x}")));
    }

    private static void AssertNone(IEnumerable<string> wrong)
    {
        var all = wrong.Distinct().ToList();
        Assert.True(all.Count == 0, "The phone app would break:\n" + string.Join('\n', all));
    }

    private sealed record Data(Guid Everyday, Guid Card, Guid Loan, Guid Tracking, Guid Category, Guid OtherCategory);

    /// <summary>One of everything the app shows. All of it is invented.</summary>
    private static async Task<Data> SeedAsync(FixedDateApp app)
    {
        var api = app.Api;
        var everyday = await api.CreateAccount("Everyday", openingCents: 900_000);
        var card = await api.CreateAccount("Card", "credit", -5_000);
        var loan = await api.CreateAccount("Home loan", "loan", -30_000_000, loan: new { rateBasisPoints = 590, repaymentCents = 245_000, frequency = "monthly", nextDue = "2026-12-20" });
        var tracking = await api.CreateAccount("House", "tracking", 50_000_000, trackingKind: "property");
        await api.Ok(api.Post("/api/scheduled-items", new { kind = "pay", name = "Pay", amountCents = 200_000, startDate = "2026-12-17", schedule = new { pattern = "everyNWeeks", everyN = 2, anchor = "2026-12-17" } }));

        var groceries = await app.Category("Groceries");
        await app.SetNeed(groceries, "weekly", 20_000);
        var holiday = await app.Category("Holiday");
        var insurance = await app.Category("Insurance");
        await app.MonthlyBill("Insurance", insurance, 12_000, 22, "2026-12-22");
        var buffer = await app.Category("Buffer");
        await api.Ok(api.Patch($"/api/categories/{buffer}", new { isMonthlyBuffer = true }));
        var bills = await api.CreateGroup("Bills");
        var utilities = await api.CreateCategory(bills, "Utilities");
        await app.SetNeed(await api.CreateCategory(bills, "Water", utilities), "monthly", 4_000);
        var power = await api.CreateCategory(bills, "Power", utilities);
        await app.MonthlyBill("Power", power, 9_000, 23, "2026-12-23");
        await app.Allocate("2026-12", holiday, 100_000);
        await app.Allocate("2026-12", groceries, 50_000);

        await api.CreateTransaction(new { accountId = everyday, date = "2026-12-08", amountCents = -4_500, payeeName = "Corner Store", categoryId = groceries });
        await api.CreateTransaction(new { accountId = everyday, date = "2026-12-08", amountCents = 8_000, payeeName = "Corner Store", isIncome = true });
        await api.CreateTransaction(new
        {
            accountId = card, date = "2026-12-08", amountCents = -900, payeeName = "Corner Market",
            splits = new object[] { new { categoryId = groceries, amountCents = -600 }, new { categoryId = holiday, amountCents = -300 } },
        });
        await api.CreateTransaction(new { accountId = everyday, date = "2026-12-08", amountCents = -2_000, transferAccountId = card });
        await ImportKit.AddAsync(app.Services, ImportKit.Transfer(everyday, "src:1", loan, "src:2", state: TransactionState.Uncleared, date: "2026-12-07"));
        await ImportKit.AddAsync(app.Services, ImportKit.Transfer(everyday, "src:3", tracking, "src:4", state: TransactionState.Uncleared, date: "2026-12-07"));
        // A leg whose other side is missing, as only data written outside the app can be.
        await ImportKit.AddAsync(app.Services, ImportKit.Transfer(everyday, "src:5", loan, "src:6", state: TransactionState.Uncleared, date: "2026-12-06"));
        await app.WithDbAsync(async db =>
        {
            db.Remove(db.Set<Transaction>().Single(t => t.ImportId == "src:6"));
            await db.SaveChangesAsync();
        });
        return new Data(everyday, card, loan, tracking, holiday, groceries);
    }

    private static async Task<(int Status, string Text)> SendAsync(TestApi api, Data data, PhoneContract.Call call, string query, string body, bool fresh = true)
    {
        var row = body.Contains("{account}", StringComparison.Ordinal) ? (await TypedAsync(api, data)).Id
            // Only a loan's own row may be left with no category when its payment becomes an ordinary transaction.
            : body.Contains("\"transferAccountId\":null,\"categoryId\":null", StringComparison.Ordinal) ? (await api.CreateTransaction(new { accountId = data.Loan, date = "2026-12-09", amountCents = 1_300, transferAccountId = data.Everyday })).Id()
            : fresh || (body + call.Path).Contains("{transaction}", StringComparison.Ordinal) ? await WaitingAsync(api, data, bare: body.Contains("\"splits\":[{", StringComparison.Ordinal) || MakesABareRowATransfer(body)) : Guid.Empty;
        var step = call.Path.Contains("{step}", StringComparison.Ordinal) ? (await TypedAsync(api, data)).Step! : "";
        // Only a transfer with a tracking account takes a category of the person's own.
        var other = body.Contains("{category}", StringComparison.Ordinal) ? data.Tracking : data.Card;
        string Fill(string text) => Replace(Replace(text, "{category}", data.Category, data.OtherCategory), "\"{cents}\"", "2500")
            .Replace("{budget}", api.BudgetId.ToString(), StringComparison.Ordinal).Replace("{month}", "2026-12", StringComparison.Ordinal)
            .Replace("{transaction}", row.ToString(), StringComparison.Ordinal).Replace("{step}", step, StringComparison.Ordinal)
            .Replace("{account}", data.Everyday.ToString(), StringComparison.Ordinal).Replace("{transferAccount}", other.ToString(), StringComparison.Ordinal).Replace("{date}", "2026-12-09", StringComparison.Ordinal)
            .Replace("{number}", "100", StringComparison.Ordinal).Replace("{text}", "Corner", StringComparison.Ordinal);
        var response = await api.Send(new HttpMethod(call.Method), Fill(call.Path + query), Fill(body));
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>The app clears a category the row has when it becomes a transfer with none, so a body that clears nothing is for a row that has none.</summary>
    private static bool MakesABareRowATransfer(string body) => body.Contains("{transferAccount}", StringComparison.Ordinal) && !body.Contains("\"categoryId\"", StringComparison.Ordinal);

    private static int _rows;

    /// <summary>A bank row waiting for approval. A <paramref name="bare"/> one has no category yet, and the amount a listed split's line adds up to.</summary>
    private static async Task<Guid> WaitingAsync(TestApi api, Data data, bool bare = false)
    {
        var answer = await api.Ingest(data.Everyday, new { importId = "row-" + Interlocked.Increment(ref _rows).ToString(CultureInfo.InvariantCulture), date = "2026-12-09", amountCents = bare ? 2_500 : -1_200, payeeName = bare ? "Corner Split " + _rows.ToString(CultureInfo.InvariantCulture) : "Corner Store" });
        return answer.GetProperty("results")[0].GetProperty("transactionId").GetGuid();
    }

    /// <summary>A bank feed's row waiting for approval, under the name the bank gives, which no person has confirmed.</summary>
    private static async Task<Guid> FromTheBankAsync(FixedDateApp app, Data data, string named)
    {
        await ImportKit.AddAsync(app.Services, ImportKit.Plain(data.Everyday, "bank-feed:" + named, payeeName: named, date: "2026-12-09"));
        var id = Guid.Empty;
        await app.WithDbAsync(async db =>
        {
            id = db.Set<Transaction>().Single(t => t.ImportId == "bank-feed:" + named).Id;
            db.Set<Payee>().Single(p => p.Name == named).IsProvisional = true;
            await db.SaveChangesAsync();
        });
        return id;
    }

    /// <summary>A row typed by hand, and the step that undoes it.</summary>
    private static async Task<(Guid Id, string? Step)> TypedAsync(TestApi api, Data data)
    {
        var made = await api.CreateTransaction(new { accountId = data.Everyday, date = "2026-12-09", amountCents = -1_300, categoryId = data.Category });
        return (made.Id(), made.Str("undoStepId"));
    }

    /// <summary>The first mention becomes <paramref name="one"/>, any after it <paramref name="two"/>: a move needs two categories.</summary>
    private static string Replace(string text, string what, Guid one, Guid two)
    {
        var at = text.IndexOf(what, StringComparison.Ordinal);
        return at < 0 ? text : text[..at] + one + text[(at + what.Length)..].Replace(what, two.ToString(), StringComparison.Ordinal);
    }

    private static string Replace(string text, string what, string by) => text.Replace(what, by, StringComparison.Ordinal);
}
