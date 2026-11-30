using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Accounts;
using Microsoft.EntityFrameworkCore;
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

        var line = Line(app, $"/api/budgets/{TestHost.DefaultBudgetId}/undo-steps/not-a-step/undo");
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
