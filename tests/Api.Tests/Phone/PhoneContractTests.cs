using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.AspNetCore.WebUtilities;

namespace Budgeting.Api.Tests.Phone;

/// <summary>
/// The server keeps what an installed phone app relies on (docs/SPEC.md 4.41): each request it makes is accepted, and each
/// answer holds the fields it reads, of the types it reads. A failure here is a phone app that breaks when its server is
/// updated: keep the field or the request, or ask the owner to raise <c>AppVersion.OldestPhoneApp</c>.
/// </summary>
public sealed class PhoneContractTests
{
    private static readonly string[] SignIn = ["GET /auth/config", "GET /auth/me", "GET /auth/oidc/start", "POST /auth/login", "POST /auth/logout", "POST /auth/app/session"];

    [Fact]
    public async Task Every_listed_request_is_accepted_and_its_answer_holds_every_field_the_app_reads()
    {
        var contract = PhoneContract.Read();
        // A clock that moves on every read: the undo steps are kept in the order they were made.
        using var app = new FixedDateApp(new SteppingClock(new DateTimeOffset(2026, 12, 10, 2, 0, 0, TimeSpan.Zero)));
        var api = app.Api;
        var data = await SeedAsync(app);
        var calls = contract.Calls.Where(c => !SignIn.Contains(c.Name)).ToList();
        var wrong = new List<string>();

        foreach (var call in calls)
        foreach (var query in call.Queries)
        foreach (var body in call.Bodies)
        {
            var row = body.Contains("{account}", StringComparison.Ordinal) ? await TypedAsync(api, data) : (Id: await WaitingAsync(api, data), Step: (string?)null);
            var step = call.Path.Contains("{step}", StringComparison.Ordinal) ? (await TypedAsync(api, data)).Step! : "";
            string Fill(string text) => Replace(Replace(text, "{category}", data.Category, data.OtherCategory), "\"{cents}\"", "2500")
                .Replace("{budget}", api.BudgetId.ToString(), StringComparison.Ordinal).Replace("{month}", "2026-12", StringComparison.Ordinal)
                .Replace("{transaction}", row.Id.ToString(), StringComparison.Ordinal).Replace("{step}", step, StringComparison.Ordinal)
                .Replace("{account}", data.Everyday.ToString(), StringComparison.Ordinal).Replace("{date}", "2026-12-09", StringComparison.Ordinal)
                .Replace("{number}", "100", StringComparison.Ordinal).Replace("{text}", "Corner", StringComparison.Ordinal);

            var response = await api.Send(new HttpMethod(call.Method), Fill(call.Path + query), Fill(body));
            var text = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode) { wrong.Add($"{call.Name}{query} {body} was refused: {(int)response.StatusCode} {text}"); continue; }
            if (text.Length > 0) wrong.AddRange(contract.Wrong(call, JsonDocument.Parse(text).RootElement));
        }

        AssertNone(wrong.Concat(contract.NeverSent(calls)));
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
        var back = await app.RoundTripAsync(app.Client(), start.Path + Assert.Single(start.Queries).Replace("{challenge}", challenge, StringComparison.Ordinal), "phone-subject");
        const string address = "io.github.pitslug.dosh://signed-in?code=";
        Assert.StartsWith(address, back.Headers.Location!.OriginalString, StringComparison.Ordinal);
        var bySingleSignOn = app.Client();
        await SendAsync(bySingleSignOn, "POST /auth/app/session", ("{code}", back.Headers.Location!.OriginalString[address.Length..]), ("{verifier}", verifier));
        await SendAsync(bySingleSignOn, "GET /auth/me");

        AssertNone(wrong.Concat(contract.NeverSent(SignIn.Select(Listed))));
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

    private sealed record Data(Guid Everyday, Guid Category, Guid OtherCategory);

    /// <summary>One of everything the app shows. All of it is invented.</summary>
    private static async Task<Data> SeedAsync(FixedDateApp app)
    {
        var api = app.Api;
        var everyday = await api.CreateAccount("Everyday", openingCents: 900_000);
        var card = await api.CreateAccount("Card", "credit", -5_000);
        var loan = await api.CreateAccount("Home loan", "loan", -30_000_000, loan: new { rateBasisPoints = 590, repaymentCents = 245_000, frequency = "monthly", nextDue = "2026-12-20" });
        var tracking = await api.CreateAccount("House", "tracking", 50_000_000, trackingKind: "property");
        await api.Ok(api.Post("/api/scheduled-items", new { kind = "pay", name = "Pay", amountCents = 200_000, accountId = everyday, startDate = "2026-12-17", schedule = new { pattern = "everyNWeeks", intervalWeeks = 2, anchor = "2026-12-17" } }));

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
        return new Data(everyday, holiday, groceries);
    }

    private static int _rows;

    /// <summary>A bank row waiting for approval.</summary>
    private static async Task<Guid> WaitingAsync(TestApi api, Data data)
    {
        var answer = await api.Ingest(data.Everyday, new { importId = "row-" + Interlocked.Increment(ref _rows).ToString(CultureInfo.InvariantCulture), date = "2026-12-09", amountCents = -1_200, payeeName = "Corner Store" });
        return answer.GetProperty("results")[0].GetProperty("transactionId").GetGuid();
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
