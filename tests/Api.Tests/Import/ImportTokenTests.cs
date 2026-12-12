using System.Net;
using System.Net.Http.Json;
using System.Text;
using Budgeting.Api.Import;
using Budgeting.Api.Import.Ynab;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// The token and the outbound requests (SPEC 4.11, "Endpoints"): the token is never logged, returned or stored, whatever
/// happens; a malformed one is refused before any request; requests go only to the fixed address and never follow a
/// redirect. Every request lands on the stub; nothing reaches the network.
/// </summary>
public class ImportTokenTests
{
    [Fact]
    public async Task The_token_appears_in_no_log_line_response_or_table_whatever_happens()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        var bodies = new List<string>();
        async Task Send(Task<HttpResponseMessage> request) => bodies.Add(await (await request).Content.ReadAsStringAsync());
        var body = new { token = StubYnab.Token, planId = app.X.PlanId };

        // Success: list, preview and apply.
        await Send(app.Post("plans", body));
        var preview = await app.PreviewOk();
        bodies.Add(preview.GetRawText());
        await Send(app.Apply(preview.Str("planHash")!));

        // Malformed tokens are refused before any request is made.
        var seen = app.Stub.Requests.Count;
        foreach (var bad in new[] { StubYnab.Token + "!", "invented token with spaces", new string('a', 201), "" })
        {
            var response = await app.Post("preview", new { token = bad, planId = app.X.PlanId });
            Assert.Equal(YnabImportService.BadToken, await TestApi.Problem(response, HttpStatusCode.BadRequest));
        }
        Assert.Equal(seen, app.Stub.Requests.Count);

        // The provider refusing, limiting, timing out, answering nonsense or too much, and the importer throwing.
        (Action Arrange, HttpStatusCode Status, string Detail)[] failures =
        [
            (() => app.Stub.Status = HttpStatusCode.Unauthorized, HttpStatusCode.BadRequest, YnabClient.TokenRefused),
            (() => app.Stub.Status = HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable, YnabClient.LimitReached),
            (() => app.Stub.Throw = new TaskCanceledException("invented timeout", new TimeoutException()), HttpStatusCode.BadGateway, YnabClient.Unreachable),
            (() => app.Stub.RawBody = "{\"data\": {\"plans\": [ not json", HttpStatusCode.BadGateway, YnabClient.Unreadable),
            (() => { app.Stub.RawBody = "{}"; app.Stub.ClaimedLength = YnabJson.MaxBytes + 1; }, HttpStatusCode.BadGateway, YnabClient.TooLarge),
        ];
        foreach (var (arrange, status, detail) in failures)
        {
            (app.Stub.Status, app.Stub.Throw, app.Stub.RawBody, app.Stub.ClaimedLength) = (null, null, null, null);
            arrange();
            var response = await app.Preview();
            var text = await response.Content.ReadAsStringAsync();
            bodies.Add(text);
            Assert.True(status == response.StatusCode, $"{(int)response.StatusCode}: {text}");
            Assert.Contains(detail, text);
            Assert.DoesNotContain("invented provider text", text);
        }
        (app.Stub.Status, app.Stub.Throw, app.Stub.RawBody, app.Stub.ClaimedLength) = (null, null, null, null);

        app.X.Set("tx-bakery", nameof(YnabTransaction.Memo), "one more change");
        var again = await app.PreviewOk();
        app.Thrower.Armed = true;
        var thrown = await app.Apply(again.Str("planHash")!);
        var thrownText = await thrown.Content.ReadAsStringAsync();
        bodies.Add(thrownText);
        Assert.Equal(HttpStatusCode.InternalServerError, thrown.StatusCode);
        Assert.Contains(ImportFeature.Failed, thrownText);
        Assert.DoesNotContain("invented failure", thrownText);

        var dump = await app.DumpAsync();
        Assert.All(bodies, b => Assert.DoesNotContain(StubYnab.Token, b));
        Assert.DoesNotContain(StubYnab.Token, dump);
        Assert.NotEmpty(app.Logs.Lines);
        Assert.DoesNotContain(StubYnab.Token, app.Logs.All);
        Assert.Contains(app.Logs.Lines, l => l.Contains("An import failed (InvalidOperationException)", StringComparison.Ordinal));
        Assert.All(app.Stub.Requests, r => Assert.Equal("Bearer " + StubYnab.Token, r.Authorization));
    }

    [Fact]
    public async Task A_token_with_spaces_around_it_is_trimmed_and_used()
    {
        using var app = new ImportApp();
        var plans = await app.Api.Ok(app.Post("plans", new { token = "  " + StubYnab.Token + "\n" }));
        Assert.Single(plans.EnumerateArray());
        Assert.Equal("Bearer " + StubYnab.Token, Assert.Single(app.Stub.Requests).Authorization);
    }

    [Theory]
    [InlineData("https://elsewhere.example/v1")]
    [InlineData("../../somewhere")]
    [InlineData("0b5e7c1a-3f2d-4e8b-9a61-2c4d6e8f0a1b/../../x")]
    [InlineData("0b5e7c1a-3f2d-4e8b-9a61-2c4d6e8f0a1b?x=1")]
    public async Task A_plan_id_that_is_not_a_uuid_is_refused_before_any_request(string planId)
    {
        using var app = new ImportApp();
        await TestApi.Problem(await app.Preview(planId: planId), HttpStatusCode.BadRequest);
        Assert.Empty(app.Stub.Requests);
    }

    [Fact]
    public async Task Every_request_goes_to_the_fixed_address_by_get_with_the_token_in_a_header_only()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        Assert.NotEmpty(app.Stub.Requests);
        foreach (var r in app.Stub.Requests)
        {
            Assert.Equal(HttpMethod.Get, r.Method);
            Assert.Equal(("https", "api.ynab.com"), (r.Uri.Scheme, r.Uri.Host));
            Assert.True(r.Uri.AbsolutePath == "/v1/plans" || r.Uri.AbsolutePath == "/v1/plans/" + ExportBuilder.DefaultPlanId, r.Uri.ToString());
            Assert.Equal("", r.Uri.Query);
            Assert.DoesNotContain(StubYnab.Token, r.Uri.ToString());
        }
    }

    [Fact]
    public async Task A_redirect_is_not_followed_and_the_token_is_not_sent_on()
    {
        using var app = new ImportApp();
        app.Stub.RedirectTo = "https://elsewhere.example/v1/plans";
        Assert.Equal(YnabClient.Unreachable, await TestApi.Problem(await app.Post("plans", new { token = StubYnab.Token }), HttpStatusCode.BadGateway));
        var only = Assert.Single(app.Stub.Requests);
        Assert.Equal("api.ynab.com", only.Uri.Host);
    }

    [Fact]
    public void The_production_handler_follows_no_redirects_and_keeps_no_cookies()
    {
        using var handler = Assert.IsType<SocketsHttpHandler>(new YnabHttpHandlerFactory().Create());
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.False(handler.UseProxy);
        Assert.Equal(TimeSpan.FromSeconds(60), YnabClient.Timeout);
        Assert.Equal("https://api.ynab.com/v1", YnabClient.BaseAddress);
    }

    [Fact]
    public async Task An_answer_over_the_size_limit_or_too_deep_is_refused_when_read()
    {
        var big = new MemoryStream(Encoding.UTF8.GetBytes("{\"data\":{\"plans\":[" + string.Join(",", Enumerable.Repeat("{\"id\":\"x\"}", 200)) + "]}}"));
        var tooLarge = await Assert.ThrowsAsync<YnabAnswerUnreadableException>(() =>
            YnabJson.ReadAsync<YnabEnvelope<YnabPlanListData>>(big, CancellationToken.None, maxBytes: 100));
        Assert.True(tooLarge.TooLarge);

        // An unknown field is skipped, but its depth still counts.
        var deep = new MemoryStream(Encoding.UTF8.GetBytes("{\"data\":{\"unknown\":" + new string('[', 40) + new string(']', 40) + "}}"));
        var tooDeep = await Assert.ThrowsAsync<YnabAnswerUnreadableException>(() =>
            YnabJson.ReadAsync<YnabEnvelope<YnabPlanListData>>(deep, CancellationToken.None));
        Assert.False(tooDeep.TooLarge);
    }

    [Fact]
    public async Task An_answer_holding_a_lone_surrogate_escape_is_unreadable_never_a_server_error()
    {
        var lone = "x" + (char)92 + "uD800y";
        var answer = new MemoryStream(Encoding.UTF8.GetBytes("{\"data\":{\"plans\":[{\"id\":\"p1\",\"name\":\"" + lone + "\"}]}}"));

        var unreadable = await Assert.ThrowsAsync<YnabAnswerUnreadableException>(() =>
            YnabJson.ReadAsync<YnabEnvelope<YnabPlanListData>>(answer, CancellationToken.None));

        Assert.False(unreadable.TooLarge);
    }
}
