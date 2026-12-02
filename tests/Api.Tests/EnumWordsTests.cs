using System.Net;
using System.Text.Json;
using Budgeting.Api.Logging;
using Budgeting.Api.Tests.Budget;
using Microsoft.EntityFrameworkCore;
using NeedRow = Budgeting.Api.Categories.Need;

namespace Budgeting.Api.Tests;

/// <summary>
/// A request names every choice by its word: the JSON options refuse a number (or a numeric string) for an enum, so a
/// value outside the enum can never be stored and break a later read. Each refusal is a 400 problem body with a trace id
/// and the one set of words (<see cref="RequestLog.UnreadableDetail"/>; a PATCH body read by <c>PatchBody</c> adds the
/// field). Bodies are written with single quotes and turned into JSON, and every refused body is also sent with the word,
/// which is accepted, so only the number is what is refused.
/// </summary>
public class EnumWordsTests
{
    private static string Json(string singleQuoted) => singleQuoted.Replace('\'', '"');

    /// <summary>Asserts a 400 problem with a trace id and the bind-refusal words; a PatchBody body adds " Field: path.".</summary>
    private static async Task<JsonElement> Refused(Task<HttpResponseMessage> request, bool patchBody = false)
    {
        var response = await request;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"Expected 400, got {(int)response.StatusCode}: {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = JsonDocument.Parse(text).RootElement;
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("traceId").GetString()));
        var detail = body.GetProperty("detail").GetString();
        if (patchBody) Assert.StartsWith(RequestLog.UnreadableDetail + " Field: $.", detail, StringComparison.Ordinal);
        else Assert.Equal(RequestLog.UnreadableDetail, detail);
        return body;
    }

    /// <summary>Sends the template with the number (refused) and then with the word (accepted).</summary>
    private static async Task NumberRefusedWordAccepted(TestApi api, HttpMethod method, string url, string template, string number, string word, bool patchBody = false)
    {
        await Refused(api.Send(method, url, Json(template.Replace("CHOICE", number))), patchBody);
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
    [InlineData("{'kind':'weekly','amountCents':'lots'}")]
    [InlineData("{'kind':'weekly',")]
    public async Task A_need_whose_kind_or_mode_is_not_named_by_its_word_is_refused_and_nothing_is_stored(string body)
    {
        using var app = new FixedDateApp("2026-11-30");
        var rent = await app.Category("Rent");

        await Refused(app.Api.Send(HttpMethod.Put, $"/api/categories/{rent}/need", Json(body)));

        await app.WithDbAsync(async db => Assert.Empty(await db.Set<NeedRow>().IgnoreQueryFilters().Where(n => n.CategoryId == rent).ToListAsync()));
        Assert.Equal(0, (await app.Month("2026-12")).Figures(rent).Cents("monthNeededCents"));
    }

    [Fact]
    public async Task A_refused_body_answers_neither_the_value_sent_nor_the_readers_own_words()
    {
        using var app = new FixedDateApp("2026-11-30");
        var rent = await app.Category("Rent");
        var answers = new List<string>();
        foreach (var kind in new[] { "'Numbat77123'", "77123", "'77123'" })
        {
            var refused = await app.Api.Send(HttpMethod.Put, $"/api/categories/{rent}/need", Json($"{{'kind':{kind},'amountCents':100}}"));
            answers.Add(await refused.Content.ReadAsStringAsync());
            var patched = await app.Api.Send(HttpMethod.Patch, $"/api/categories/{rent}", Json($"{{'priority':{kind}}}"));
            answers.Add(await patched.Content.ReadAsStringAsync());
        }

        Assert.All(answers, answer =>
        {
            // The trace id is random hex and could hold the marker's digits by chance, so it is taken out first.
            var body = System.Text.Json.Nodes.JsonNode.Parse(answer)!.AsObject();
            body.Remove("traceId");
            var text = body.ToJsonString();
            foreach (var leak in new[] { "Numbat", "77123", "Path:", "LineNumber", "NeedKind", "CategoryPriority", "words for", "could not be converted" })
                Assert.DoesNotContain(leak, text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(RequestLog.UnreadableDetail, text, StringComparison.Ordinal);
        });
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

        // The same item patched (a PatchBody body: the words name the field).
        var item = $"{Items}/{(await app.Api.Get(Items))[0].Id()}";
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Patch, item, "{'mode':CHOICE}", "1", "'setAside'", patchBody: true);
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Patch, item, "{'kind':CHOICE}", "'0'", "'bill'", patchBody: true);
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Patch, item,
            "{'schedule':{'pattern':CHOICE,'dayOfMonth':20,'everyN':1,'anchor':'2026-12-01','weekendRule':'none'}}", "1", "'monthlyOnDay'", patchBody: true);
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Patch, item,
            "{'schedule':{'pattern':'monthlyOnDay','dayOfMonth':20,'everyN':1,'anchor':'2026-12-01','weekendRule':CHOICE}}", "2", "'nextWeekday'", patchBody: true);

        const string Preview = "/api/scheduled-items/preview";
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Post, Preview,
            "{'startDate':'2026-12-01','schedule':{'pattern':'monthlyNthWeekday','nth':CHOICE,'weekday':'friday'}}", "0", "'first'");
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Post, Preview,
            "{'startDate':'2026-12-01','schedule':{'pattern':'monthlyNthWeekday','nth':'first','weekday':CHOICE}}", "5", "'friday'");
    }

    [Fact]
    public async Task Accounts_refuse_a_number_for_group_tracking_kind_and_loan_frequency_when_created_or_changed()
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

        var accounts = (await app.Api.Get("/api/accounts")).EnumerateArray().ToDictionary(a => a.Str("name")!, a => a.Id());
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Patch, $"/api/accounts/{accounts["Worded 1"]}", "{'group':CHOICE}", "0", "'cash'");
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Patch, $"/api/accounts/{accounts["Worded 2"]}", "{'trackingKind':CHOICE}", "'3'", "'other'");
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Patch, $"/api/accounts/{accounts["Worded 3"]}",
            "{'loan':{'rateBasisPoints':615,'repaymentCents':1000,'frequency':CHOICE,'nextDue':'2026-12-11'}}", "2", "'monthly'");
    }

    [Fact]
    public async Task Categories_transactions_bulk_actions_and_settings_refuse_a_number_for_a_choice()
    {
        using var app = new FixedDateApp("2026-11-30");
        var food = await app.Category("Food");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 10000, asAt: "2026-11-01");
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -500, payeeName = "Shop", categoryId = food })).Id();

        await NumberRefusedWordAccepted(app.Api, HttpMethod.Patch, $"/api/categories/{food}", "{'priority':CHOICE}", "1", "'flexible'", patchBody: true);
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Patch, $"/api/transactions/{row}", "{'state':CHOICE}", "1", "'cleared'", patchBody: true);
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Post, "/api/transactions/bulk", $"{{'ids':['{row}'],'action':CHOICE}}", "0", "'unclear'");
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Put, "/api/settings", "{'weekCountWeekday':CHOICE}", "5", "'thursday'");
        await NumberRefusedWordAccepted(app.Api, HttpMethod.Put, "/api/settings", "{'weekCountWeekday':CHOICE}", "'5'", "'friday'");
    }
}
