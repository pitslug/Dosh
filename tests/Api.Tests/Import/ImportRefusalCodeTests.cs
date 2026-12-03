using System.Net;
using System.Text.Json;
using Budgeting.Api.Import;
using Budgeting.Api.Import.Ynab;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// What the web client needs to tell the import's answers apart: a <c>code</c> on each refusal it handles differently, and
/// the plan id a budget was imported from on <c>GET /budgets</c>. Every request lands on the stub; all data is invented.
/// </summary>
public class ImportRefusalCodeTests
{
    private static async Task<(HttpStatusCode Status, string? Code, string Detail)> RefusalAsync(HttpResponseMessage response)
    {
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var code = body.TryGetProperty("code", out var c) ? c.GetString() : null;
        return (response.StatusCode, code, body.GetProperty("detail").GetString()!);
    }

    [Fact]
    public async Task Another_import_running_is_refused_with_the_code_import_busy()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        app.Hold.ArmAfterFetch(app.Stub);
        var running = app.Preview();
        await app.Hold.Held.Task.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal((HttpStatusCode.Conflict, "import-busy", ImportFeature.Busy), await RefusalAsync(await app.Preview()));
        Assert.Equal((HttpStatusCode.Conflict, "import-busy", ImportFeature.Busy), await RefusalAsync(await app.Apply("whatever")));
        Assert.False(running.IsCompleted);

        app.Hold.Release.TrySetResult();
        Assert.Equal(HttpStatusCode.OK, (await running).StatusCode);
    }

    /// <summary>The lock covers the fetch from the source too, not only the work after it.</summary>
    [Fact]
    public async Task An_import_still_fetching_from_the_source_refuses_another_with_the_code_import_busy()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        var hold = app.Stub.HoldNextRequest();
        var running = app.Preview();
        try
        {
            await hold.Held.Task.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal((HttpStatusCode.Conflict, "import-busy", ImportFeature.Busy), await RefusalAsync(await app.Preview()));
            Assert.False(running.IsCompleted);
        }
        finally
        {
            hold.Release.TrySetResult();
        }
        Assert.Equal(HttpStatusCode.OK, (await running).StatusCode);
    }

    /// <summary>A provider's refusal with an SQLSTATE, as Npgsql raises it.</summary>
    private sealed class FakeDbException(string state) : System.Data.Common.DbException("invented refusal")
    {
        public override string SqlState => state;
    }

    public static TheoryData<string> Clashes => new() { "concurrency", "serialisation in a save", "serialisation at commit" };

    private static Exception Clash(string kind) => kind switch
    {
        "concurrency" => new DbUpdateConcurrencyException("invented clash"),
        "serialisation in a save" => new DbUpdateException("invented clash", new InvalidOperationException("wrapped", new FakeDbException("40001"))),
        _ => new FakeDbException("40001"),
    };

    [Theory]
    [MemberData(nameof(Clashes))]
    public async Task A_database_clash_during_apply_is_refused_with_the_code_try_again(string kind)
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        var preview = await app.PreviewOk();
        app.Thrower.Exception = Clash(kind);
        app.Thrower.Armed = true;

        Assert.Equal((HttpStatusCode.Conflict, "try-again", ImportFeature.TryAgain), await RefusalAsync(await app.Apply(preview.Str("planHash")!)));
    }

    /// <summary>A failure a retry cannot fix (a value too long, say) is not a clash: it is a 500 with no code.</summary>
    [Fact]
    public async Task Any_other_database_failure_during_apply_is_a_500_not_try_again()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        var preview = await app.PreviewOk();
        app.Thrower.Exception = new DbUpdateException("invented failure", new FakeDbException("22001"));
        app.Thrower.Armed = true;

        Assert.Equal((HttpStatusCode.InternalServerError, (string?)null, ImportFeature.Failed), await RefusalAsync(await app.Apply(preview.Str("planHash")!)));
    }

    [Fact]
    public async Task An_answer_that_cannot_be_read_is_502_with_the_code_source_unreadable()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        app.Stub.RawBody = "{\"data\": {\"plans\": [ not json";

        Assert.Equal((HttpStatusCode.BadGateway, "source-unreadable", YnabClient.Unreadable), await RefusalAsync(await app.Preview()));
        app.Stub.RawBody = "{}";
        Assert.Equal((HttpStatusCode.BadGateway, "source-unreadable", YnabClient.Unreadable), await RefusalAsync(await app.Post("plans", new { token = StubYnab.Token })));
    }

    [Fact]
    public async Task An_answer_over_the_size_limit_is_502_with_the_code_source_too_large()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        app.Stub.RawBody = "{}";
        app.Stub.ClaimedLength = YnabJson.MaxBytes + 1;

        Assert.Equal((HttpStatusCode.BadGateway, "source-too-large", YnabClient.TooLarge), await RefusalAsync(await app.Preview()));
    }

    [Fact]
    public async Task A_source_that_cannot_be_reached_is_502_with_no_code()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        app.Stub.Throw = new TaskCanceledException("invented timeout", new TimeoutException());

        Assert.Equal((HttpStatusCode.BadGateway, (string?)null, YnabClient.Unreachable), await RefusalAsync(await app.Preview()));
    }

    [Fact]
    public async Task Get_budgets_carries_the_plan_id_a_budget_was_imported_from_or_null()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        JsonElement Item(JsonElement list) => list.EnumerateArray().Single(b => b.Id() == app.Budget);

        var before = Item(await app.Api.Ok(app.Api.Client.GetAsync("/api/budgets")));
        Assert.Equal(JsonValueKind.Null, before.GetProperty("importSourceId").ValueKind);

        await app.ImportOk();

        var after = Item(await app.Api.Ok(app.Api.Client.GetAsync("/api/budgets")));
        Assert.Equal(app.X.PlanId, after.Str("importSourceId"));
    }
}
