using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Budget;
using Microsoft.EntityFrameworkCore;
using NeedRow = Budgeting.Api.Categories.Need;

namespace Budgeting.Api.Tests;

/// <summary>
/// A request names every choice by its word: the JSON options refuse a number (or a numeric string) for an enum, so a
/// value outside the enum can never be stored and break a later read. Each refusal is a 400 problem body with a trace id.
/// Bodies are written with single quotes and turned into JSON, and every refused body is also sent with the word, which
/// is accepted, so only the number is what is refused.
/// </summary>
public class EnumWordsTests
{
    /// <summary>The words a body that will not bind is answered with.</summary>
    private const string Unreadable = "A value in the request has the wrong type, or is not one of the choices its field takes.";

    private static string Json(string singleQuoted) => singleQuoted.Replace('\'', '"');

    private static async Task<JsonElement> Refused(Task<HttpResponseMessage> request)
    {
        var response = await request;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"Expected 400, got {(int)response.StatusCode}: {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = JsonDocument.Parse(text).RootElement;
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("traceId").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("detail").GetString()));
        return body;
    }

    /// <summary>Sends the template with the number (refused) and then with the word (accepted).</summary>
    private static async Task NumberRefusedWordAccepted(TestApi api, HttpMethod method, string url, string template, string number, string word)
    {
        await Refused(api.Send(method, url, Json(template.Replace("CHOICE", number))));
        await api.Ok(api.Send(method, url, Json(template.Replace("CHOICE", word))));
    }

    [Theory]
    [InlineData("{'kind':7,'amountCents':100}")]
    [InlineData("{'kind':3,'amountCents':100}")]
    [InlineData("{'kind':0,'amountCents':100}")]
    [InlineData("{'kind':'7','amountCents':100}")]
    [InlineData("{'kind':'3','amountCents':100}")]
    [InlineData("{'kind':'nonsense','amountCents':100}")]
    [InlineData("{'kind':'weekly','amountCents':100,'mode':7}")]
    [InlineData("{'kind':'weekly','amountCents':100,'mode':1}")]
    [InlineData("{'kind':'weekly','amountCents':100,'mode':'7'}")]
    [InlineData("{'kind':'weekly','amountCents':100,'mode':'sometimes'}")]
    public async Task A_need_whose_kind_or_mode_is_not_named_by_its_word_is_refused_and_nothing_is_stored(string body)
    {
        using var app = new FixedDateApp("2026-11-30");
        var rent = await app.Category("Rent");

        var problem = await Refused(app.Api.Send(HttpMethod.Put, $"/api/categories/{rent}/need", Json(body)));

        Assert.Equal(Unreadable, problem.GetProperty("detail").GetString());
        await app.WithDbAsync(async db => Assert.Empty(await db.Set<NeedRow>().IgnoreQueryFilters().Where(n => n.CategoryId == rent).ToListAsync()));
        Assert.Equal(0, (await app.Month("2026-12")).Figures(rent).Cents("monthNeededCents"));
    }

    [Fact]
    public async Task Scheduled_items_refuse_a_number_for_kind_mode_pattern_weekend_rule_nth_and_weekday()
    {
        using var app = new FixedDateApp("2026-11-30");
        var rates = await app.Category("Rates");
        string Item(string kind, string mode, string pattern, string weekend) =>
            $"{{'kind':{kind},'name':'Rates','amountCents':1000,'categoryId':'{rates}','startDate':'2026-12-01','mode':{mode},'isActive':false," +
            $"'schedule':{{'pattern':{pattern},'dayOfMonth':15,'everyN':1,'anchor':'2026-12-01','weekendRule':{weekend}}}}}";
        const string Items = "/api/scheduled-items";
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Post, Items, Item("CHOICE", "'topUp'", "'monthlyOnDay'", "'none'"), "0", "'bill'");
        Assert.True((await app.Api.Delete($"{Items}/{(await app.Api.Get(Items))[0].Id()}")).IsSuccessStatusCode);
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Post, Items, Item("'bill'", "CHOICE", "'monthlyOnDay'", "'none'"), "1", "'setAside'");
        Assert.True((await app.Api.Delete($"{Items}/{(await app.Api.Get(Items))[0].Id()}")).IsSuccessStatusCode);
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Post, Items, Item("'bill'", "'topUp'", "CHOICE", "'none'"), "1", "'monthlyOnDay'");
        Assert.True((await app.Api.Delete($"{Items}/{(await app.Api.Get(Items))[0].Id()}")).IsSuccessStatusCode);
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Post, Items, Item("'bill'", "'topUp'", "'monthlyOnDay'", "CHOICE"), "1", "'none'");
        Assert.Equal(1, (await app.Api.Get(Items)).GetArrayLength());

        const string Preview = "/api/scheduled-items/preview";
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Post, Preview,
            "{'startDate':'2026-12-01','schedule':{'pattern':'monthlyNthWeekday','nth':CHOICE,'weekday':'friday'}}", "0", "'first'");
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Post, Preview,
            "{'startDate':'2026-12-01','schedule':{'pattern':'monthlyNthWeekday','nth':'first','weekday':CHOICE}}", "5", "'friday'");
    }

    [Fact]
    public async Task Accounts_refuse_a_number_for_group_tracking_kind_and_loan_frequency()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cases = new[]
        {
            ("{'name':'NAME','group':CHOICE,'openingCents':0,'asAt':'2026-11-01'}", "0", "'cash'"),
            ("{'name':'NAME','group':'tracking','trackingKind':CHOICE,'openingCents':100,'asAt':'2026-11-01'}", "0", "'property'"),
            ("{'name':'NAME','group':'loan','openingCents':-100000,'asAt':'2026-11-01','loan':{'rateBasisPoints':615,'repaymentCents':1000,'frequency':CHOICE,'nextDue':'2026-12-11'}}", "1", "'fortnightly'"),
        };
        var n = 0;
        foreach (var (template, number, word) in cases)
        {
            await Refused(app.Api.Send(HttpMethod.Post, "/api/accounts", Json(template.Replace("NAME", "Numbered").Replace("CHOICE", number))));
            await app.Api.Ok(app.Api.Send(HttpMethod.Post, "/api/accounts", Json(template.Replace("NAME", $"Worded {++n}").Replace("CHOICE", word))));
        }
        Assert.DoesNotContain((await app.Api.Get("/api/accounts")).EnumerateArray(), a => a.Str("name") == "Numbered");
    }

    [Fact]
    public async Task Categories_transactions_bulk_actions_and_settings_refuse_a_number_for_a_choice()
    {
        using var app = new FixedDateApp("2026-11-30");
        var food = await app.Category("Food");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 10000, asAt: "2026-11-01");
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -500, payeeName = "Shop", categoryId = food })).Id();

        await NumberRefusedWordAccepted(app.Api, HttpMethod.Patch, $"/api/categories/{food}", "{'priority':CHOICE}", "1", "'flexible'");
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Patch, $"/api/transactions/{row}", "{'state':CHOICE}", "1", "'cleared'");
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Post, "/api/transactions/bulk", $"{{'ids':['{row}'],'action':CHOICE}}", "0", "'unclear'");
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Put, "/api/settings", "{'weekCountWeekday':CHOICE}", "5", "'thursday'");
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Put, "/api/settings", "{'weekCountWeekday':CHOICE}", "'5'", "'friday'");
    }
}
