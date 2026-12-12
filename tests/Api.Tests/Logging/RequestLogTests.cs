using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Accounts;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.Logging;

/// <summary>
/// The request log (docs/SPEC.md 6.1): one line per refused or failed <c>/api</c> request with the problem code and the
/// trace id the body carries, never the query string; successes only at debug; the health check never.
/// </summary>
public class RequestLogTests
{
    private static LogRecord Line(LoggedApp app, string path) =>
        Assert.Single(app.Logs.Records, r => r.Category == "Budgeting.Api.Requests" && (string?)r["Path"] == path);

    [Fact]
    public async Task A_refusal_with_a_code_logs_method_path_status_code_and_the_bodys_trace_id_but_not_the_query()
    {
        using var app = new LoggedApp();
        var missing = Guid.NewGuid();
        var path = $"/api/budgets/{missing}/accounts";

        var response = await app.Client().GetAsync(path + "?q=hidden-query-text");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await ProblemBody.Read(response);

        var line = Line(app, path);
        Assert.Equal(LogLevel.Information, line.Level); // 404 is ordinary
        Assert.Equal(("GET", 404, "budget_not_found"), ((string?)line["Method"], (int?)line["Status"], (string?)line["Code"]));
        Assert.Equal(body.GetProperty("traceId").GetString(), (string?)line["Trace"]);
        Assert.False(string.IsNullOrEmpty((string?)line["Trace"]));
        Assert.IsType<long>(line["Ms"]);
        Assert.Equal(TestHost.TestUserId, line["User"]);
        Assert.StartsWith("Request refused", line.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden-query-text", app.Logs.Everything);
        Assert.Contains("code=budget_not_found", line.Formatted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refusal_from_a_feature_service_logs_its_code_too()
    {
        using var app = new LoggedApp();
        var response = await app.Client().PostAsJsonAsync($"/api/budgets/{TestHost.DefaultBudgetId}/undo-steps/not-a-step/undo", new { });
        var body = await ProblemBody.Read(response);
        Assert.True(body.TryGetProperty("code", out var code), body.ToString());

        // "not-a-step" is not a step id (a Guid), so it is written as the parameter's name.
        var line = Line(app, $"/api/budgets/{TestHost.DefaultBudgetId}/undo-steps/{{id}}/undo");
        Assert.DoesNotContain("not-a-step", app.Logs.Everything, StringComparison.Ordinal);
        Assert.Equal(code.GetString(), (string?)line["Code"]);
        Assert.Equal(body.GetProperty("traceId").GetString(), (string?)line["Trace"]);
    }

    [Fact]
    public async Task Other_client_errors_are_warnings_and_have_no_code_when_the_body_has_none()
    {
        using var app = new LoggedApp();
        var client = app.Client();
        await client.PostAsJsonAsync("/api/budgets", new { name = "Request log clash" });
        var clash = await client.PostAsJsonAsync("/api/budgets", new { name = "Request log clash" });
        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);

        var unguarded = app.Client();
        unguarded.DefaultRequestHeaders.Remove("X-Requested-With");
        var noHeader = await unguarded.PostAsJsonAsync("/api/budgets", new { name = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, noHeader.StatusCode);

        var lines = app.Logs.Records.Where(r => r.Category == "Budgeting.Api.Requests" && (string?)r["Path"] == "/api/budgets").ToList();
        Assert.Contains(lines, r => r.Level == LogLevel.Warning && (int?)r["Status"] == 409 && r["Code"] is null);
        Assert.Contains(lines, r => r.Level == LogLevel.Warning && (int?)r["Status"] == 400);
        Assert.DoesNotContain(lines, r => (int?)r["Status"] == 201); // a success is not logged at the default level
    }

    [Fact]
    public async Task Not_signed_in_is_information_and_names_no_user()
    {
        using var app = new LoggedApp(testAuth: false);
        var response = await app.Client().GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        var line = Line(app, "/api/auth/me");
        Assert.Equal(LogLevel.Information, line.Level);
        Assert.Null(line["User"]);
    }

    [Fact]
    public async Task An_unhandled_exception_is_logged_once_as_an_error_with_its_type_and_the_client_gets_a_problem_500_with_the_same_trace_id()
    {
        var thrower = new ThrowOnSave();
        using var app = new LoggedApp();
        app.Host.Interceptors.Add(thrower);
        var api = new TestApi(app.Client());
        await api.Spending(); // warm up before arming
        thrower.Armed = true;

        var response = await api.Post("/api/accounts", new { name = "Exploding account", group = "cash", openingCents = 0, asAt = "2026-11-01" });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await ProblemBody.Read(response);
        Assert.Equal(500, body.GetProperty("status").GetInt32());
        var trace = body.GetProperty("traceId").GetString();
        Assert.DoesNotContain("Quokka", body.ToString());

        var errors = app.Logs.Records.Where(r => r.Level >= LogLevel.Error).ToList();
        var error = Assert.Single(errors);
        Assert.Equal("Budgeting.Api.Requests", error.Category);
        Assert.Equal(trace, (string?)error["Trace"]);
        Assert.Equal(500, (int?)error["Status"]);
        Assert.IsType<InvalidOperationException>(error.Exception);
        Assert.Contains("System.InvalidOperationException", error.Formatted, StringComparison.Ordinal);
        Assert.Contains("   at ", error.Formatted, StringComparison.Ordinal);
        Assert.DoesNotContain("Quokka", error.Formatted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task At_debug_a_success_is_logged_at_debug_and_the_health_check_is_never_logged()
    {
        using var app = new LoggedApp(true, ("LOG_LEVEL", "debug"));
        var client = app.Client();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/health?x=1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/budgets")).StatusCode);

        var success = Line(app, "/api/budgets");
        Assert.Equal(LogLevel.Debug, success.Level);
        Assert.Equal(200, (int?)success["Status"]);
        Assert.DoesNotContain(app.Logs.Records, r => r.Category == "Budgeting.Api.Requests" && ((string?)r["Path"])?.Contains("health", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task The_cross_site_guards_refusal_is_a_problem_body_whose_trace_id_is_the_log_lines()
    {
        using var app = new LoggedApp();
        var client = app.Client();
        client.DefaultRequestHeaders.Remove("X-Requested-With");

        var response = await client.PostAsJsonAsync("/api/budgets", new { name = "Guarded" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await ProblemBody.Read(response);
        Assert.Equal(("Missing request header", "State-changing API calls must send X-Requested-With: fetch.", 400),
            (body.GetProperty("title").GetString(), body.GetProperty("detail").GetString(), body.GetProperty("status").GetInt32()));
        Assert.Equal(body.GetProperty("traceId").GetString(), (string?)Line(app, "/api/budgets")["Trace"]);
    }

    [Fact]
    public async Task A_path_no_route_matches_is_logged_as_a_fixed_word_never_as_sent()
    {
        using var app = new LoggedApp(testAuth: false);

        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/api/x%1B[31mred%E2%80%A8more%C2%85end%0Aline-secret-typed-here")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/api/" + new string('a', 400))).StatusCode);

        var lines = app.Logs.Records.Where(r => r.Category == "Budgeting.Api.Requests").ToList();
        Assert.Equal(2, lines.Count);
        Assert.All(lines, line => Assert.Equal(Budgeting.Api.Logging.RequestLog.Unmatched, (string?)line["Path"]));
        Assert.DoesNotContain("secret-typed-here", app.Logs.Everything, StringComparison.Ordinal);
        Assert.DoesNotContain("aaaaaaaa", app.Logs.Everything, StringComparison.Ordinal);
        LogPrivacyTests.AssertPlainLines(app.Logs);
    }

    [Fact]
    public async Task A_route_value_is_logged_only_when_it_parses_as_its_parameters_type()
    {
        using var app = new LoggedApp();
        var budget = TestHost.DefaultBudgetId;
        var missing = Guid.NewGuid();
        var step = Guid.NewGuid();
        var client = app.Client();

        await client.GetAsync($"/api/budgets/{budget}/budget/any.name-here");
        await client.GetAsync($"/api/budgets/{budget}/budget/2026-13");
        await client.GetAsync($"/api/budgets/not.a-budget/budget/2026-11");
        await client.PostAsJsonAsync($"/api/budgets/{budget}/undo-steps/typed%20words%20here/undo", new { });
        await client.GetAsync($"/api/budgets/{missing}/budget/2026-11");
        await client.PostAsJsonAsync($"/api/budgets/{budget}/undo-steps/{step}/undo", new { });

        var paths = app.Logs.Records.Where(r => r.Category == "Budgeting.Api.Requests").Select(r => (string?)r["Path"]).ToList();
        Assert.Equal(
            [
                $"/api/budgets/{budget}/budget/{{month}}", $"/api/budgets/{budget}/budget/{{month}}", "/api/budgets/{budgetId}/budget/2026-11",
                $"/api/budgets/{budget}/undo-steps/{{id}}/undo", $"/api/budgets/{missing}/budget/2026-11", $"/api/budgets/{budget}/undo-steps/{step}/undo",
            ],
            paths);
        foreach (var typed in new[] { "any.name-here", "2026-13", "not.a-budget", "typed" })
            Assert.DoesNotContain(typed, app.Logs.Everything, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_api_route_parameter_has_a_type_the_request_log_knows()
    {
        using var app = new LoggedApp();
        var sources = app.Services.GetRequiredService<IEnumerable<Microsoft.AspNetCore.Routing.EndpointDataSource>>();

        var parameters = sources.SelectMany(s => s.Endpoints).OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(e => e.Order < int.MaxValue && e.RoutePattern.PathSegments.Count > 0
                && e.RoutePattern.PathSegments[0].Parts is [Microsoft.AspNetCore.Routing.Patterns.RoutePatternLiteralPart { Content: "api" }])
            .SelectMany(e => e.RoutePattern.Parameters).ToList();

        Assert.NotEmpty(parameters);
        foreach (var parameter in parameters)
            Assert.True(Budgeting.Api.Logging.RequestLog.KnowsTypeOf(parameter),
                $"The route parameter {parameter.Name} has no type the request log knows: give it a :guid constraint or add it to RequestLog.ParameterTypes.");
    }

    [Fact]
    public async Task A_bad_request_exception_is_answered_with_its_own_status_and_logged_as_a_warning()
    {
        var logs = new RecordingLogs();
        await using var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
            .AddLogging(l => l.AddProvider(logs))
            .AddProblemDetails(Budgeting.Api.Logging.RequestLog.NoteProblems)
            .BuildServiceProvider();
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = services };
        http.Request.Method = "POST";
        http.Request.Path = "/api/budgets";
        http.Response.Body = new MemoryStream();
        var middleware = new Budgeting.Api.Logging.RequestLog.Middleware(
            _ => throw new Microsoft.AspNetCore.Http.BadHttpRequestException("Request body too large: Quokka", StatusCodes.Status413PayloadTooLarge),
            services.GetRequiredService<ILoggerFactory>(), TimeProvider.System);

        await middleware.InvokeAsync(http);

        Assert.Equal(StatusCodes.Status413PayloadTooLarge, http.Response.StatusCode);
        var line = Assert.Single(logs.Records, r => r.Category == "Budgeting.Api.Requests");
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.Equal(413, (int?)line["Status"]);
        Assert.DoesNotContain("Quokka", logs.Everything, StringComparison.Ordinal);
        http.Response.Body.Position = 0;
        var body = System.Text.Json.JsonDocument.Parse(http.Response.Body).RootElement;
        Assert.Equal(413, body.GetProperty("status").GetInt32());
        Assert.DoesNotContain("Quokka", body.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bad_request_exception_for_a_value_that_will_not_bind_answers_the_fixed_words_never_its_message()
    {
        // Development throws on a body that will not bind; the middleware answers it, never with the reader's message.
        await using var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
            .AddLogging()
            .AddProblemDetails(Budgeting.Api.Logging.RequestLog.NoteProblems)
            .BuildServiceProvider();
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = services };
        http.Request.Method = "PUT";
        http.Request.Path = "/api/budgets/x/categories/y/need";
        http.Response.Body = new MemoryStream();
        var middleware = new Budgeting.Api.Logging.RequestLog.Middleware(
            _ => throw new Microsoft.AspNetCore.Http.BadHttpRequestException("Failed to read parameter: the value Numbat77123 is not a NeedKind", StatusCodes.Status400BadRequest),
            services.GetRequiredService<ILoggerFactory>(), TimeProvider.System);

        await middleware.InvokeAsync(http);

        Assert.Equal(StatusCodes.Status400BadRequest, http.Response.StatusCode);
        http.Response.Body.Position = 0;
        var body = System.Text.Json.JsonDocument.Parse(http.Response.Body).RootElement;
        Assert.Equal(Budgeting.Api.Logging.RequestLog.UnreadableDetail, body.GetProperty("detail").GetString());
        Assert.DoesNotContain("Numbat77123", body.ToString(), StringComparison.Ordinal);
    }

    private sealed class ThrowOnSave : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!Armed) return ValueTask.FromResult(result);
            Armed = false;
            throw new InvalidOperationException("Quokka secret message with $987.65");
        }
    }
}
