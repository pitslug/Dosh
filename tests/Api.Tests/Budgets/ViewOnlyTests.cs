using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Budgeting.Api.Auth;
using Budgeting.Api.Budgets;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Logging;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Budgets;

/// <summary>What someone who can only view a budget may do (docs/SPEC.md 4.39): the one guard, over every endpoint.</summary>
public class ViewOnlyTests
{
    /// <summary>Every endpoint open to a viewer that is not a GET. A new one is added here only with the spec's list.</summary>
    private static readonly string[] Marked = ["POST /loan-simulator/run"];

    /// <summary>
    /// Every GET that refuses a member, all of them administrators' only. The first two write (a connection), so someone who
    /// can only view must never run them; they are GETs only because openfeed sends the browser to them. A read that calls
    /// openfeed or renews a token is never a GET (the bank accounts list and a loan's figures at its bank are POSTs).
    /// </summary>
    private static readonly string[] AdminOnlyGets =
    [
        "GET /bank-feed/callback", "GET /bank-feed/consent-return/{handle}", "GET /bank-feed/connections", "GET /assistant",
    ];

    private sealed record Answer(HttpStatusCode Status, string? Code, string Text)
    {
        public bool Succeeded => (int)Status is >= 200 and < 300;
    }

    private static HttpClient As(TestHost host, Guid userId) =>
        TestHost.As(host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }), userId);

    private static async Task<Answer> SendAsync(HttpClient client, HttpMethod method, string path, string body = "{}")
    {
        var request = new HttpRequestMessage(method, path);
        if (method != HttpMethod.Get) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        string? code = null;
        if (text.StartsWith('{') && JsonDocument.Parse(text).RootElement.TryGetProperty("code", out var c)) code = c.GetString();
        return new Answer(response.StatusCode, code, text);
    }

    private static void IsViewOnly(Answer answer) => Assert.Equal((HttpStatusCode.Forbidden, "budget_view_only"), (answer.Status, answer.Code));

    private static Task<Guid> MemberAsync(TestHost host, string stem) => BudgetKit.AddUserAsync(host.Services, $"{stem}.{Guid.NewGuid().ToString("N")[..6]}");

    /// <summary>Every budget-data row of every budget, and the budgets themselves, as text.</summary>
    internal static async Task<List<string>> RowsAsync(TestHost host)
    {
        var load = typeof(ViewOnlyTests).GetMethod(nameof(LoadAllAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var rows = new List<string>();
        await host.WithDbAsync(async db =>
        {
            var types = db.Model.GetEntityTypes().Select(e => e.ClrType)
                .Where(t => typeof(IBudgetOwned).IsAssignableFrom(t) || t == typeof(Budgeting.Api.Budgets.Budget)).ToList();
            Assert.Equal(BudgetRemoval.Deletes.Count + 1, types.Count);
            foreach (var type in types) await (Task)load.MakeGenericMethod(type).Invoke(null, [db])!;
            foreach (var entry in db.ChangeTracker.Entries())
                rows.Add($"{entry.Metadata.ClrType.Name} " + string.Join(", ", entry.Properties.Select(p => $"{p.Metadata.Name}={JsonSerializer.Serialize(p.CurrentValue)}")));
        });
        rows.Sort(StringComparer.Ordinal);
        return rows;
    }

    private static Task LoadAllAsync<T>(AppDbContext db) where T : class => db.Set<T>().IgnoreQueryFilters().LoadAsync();

    [Fact]
    public async Task A_viewer_reads_everything_a_member_reads_and_every_other_endpoint_refuses_them()
    {
        using var host = new TestHost();
        var world = await IsolationSweepTests.ArrangeAsync(new TestApi(host.CreateClient()), host);
        var prefix = $"/api/budgets/{TestHost.DefaultBudgetId}";
        Guid viewerId = await MemberAsync(host, "viewer"), editorId = await MemberAsync(host, "editor");
        await BudgetKit.GrantAsync(host.Services, viewerId, TestHost.DefaultBudgetId, canEdit: false);
        await BudgetKit.GrantAsync(host.Services, editorId, TestHost.DefaultBudgetId);
        HttpClient viewer = As(host, viewerId), editor = As(host, editorId);
        var before = await RowsAsync(host);
        Assert.Contains(before, r => r.StartsWith("Transaction ", StringComparison.Ordinal));
        Assert.Contains(before, r => r.StartsWith("Budget ", StringComparison.Ordinal));

        // An endpoint that names no method is listed as "ANY", so the sweep cannot miss it.
        var endpoints = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith(IsolationSweepTests.Prefix, StringComparison.Ordinal) == true)
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } methods ? methods : ["ANY"])
                .Select(m => (Method: m, Route: IsolationSweepTests.Key(e.RoutePattern.RawText!), Endpoint: (Endpoint)e)))
            .ToList();
        Assert.NotEmpty(endpoints);
        Assert.DoesNotContain(endpoints, e => e.Method == "ANY");

        var wrong = new List<string>();
        var refusedGets = new List<string>();
        foreach (var (method, route, _) in endpoints)
        {
            var key = $"{method} {route}";
            if (Marked.Contains(key)) continue;
            if (method is "GET" or "HEAD")
            {
                // The isolation sweep's path for this GET, with the id of a row that answers it.
                var c = IsolationSweepTests.Cases[key];
                var id = key == "GET /accounts/{id:guid}/loan-rates" ? world.Loan : c.Target?.Invoke(world) ?? Guid.Empty;
                var path = prefix + IsolationSweepTests.Fill(c.Path ?? route, id);
                var answer = await SendAsync(viewer, HttpMethod.Get, path);
                var asEditor = await SendAsync(editor, HttpMethod.Get, path);
                if (answer.Code == "budget_view_only") wrong.Add($"{key}: refused as view only");
                if (answer.Status != asEditor.Status) wrong.Add($"{key}: {(int)answer.Status} for a viewer, {(int)asEditor.Status} for an editor");
                if (answer.Status is HttpStatusCode.Forbidden or HttpStatusCode.Redirect) refusedGets.Add(key);
                else if (answer.Status != HttpStatusCode.OK) wrong.Add($"{key} ({path}): {(int)answer.Status} {answer.Text}");
                else if (answer.Text != asEditor.Text) wrong.Add($"{key}: answered a viewer and an editor differently");
            }
            else
            {
                var path = prefix + Regex.Replace(route, @"\{[A-Za-z]+(:guid)?\}", m => m.Value == "{month}" ? "2026-11" : Guid.NewGuid().ToString());
                var answer = await SendAsync(viewer, new HttpMethod(method), path);
                if ((answer.Status, answer.Code) != (HttpStatusCode.Forbidden, "budget_view_only")) wrong.Add($"{key}: {(int)answer.Status} {answer.Text}");
            }
        }
        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
        Assert.Equal(AdminOnlyGets.Order(), refusedGets.Order());
        Assert.Equal(Marked, endpoints.Where(e => e.Endpoint.Metadata.GetMetadata<OpenToViewersMetadata>() is not null).Select(e => $"{e.Method} {e.Route}"));

        var run = await SendAsync(viewer, HttpMethod.Post, $"{prefix}/loan-simulator/run",
            """{"balanceCents":1000000,"rateBasisPoints":500,"frequency":"monthly","startDate":"2026-11-01","termMonths":120}""");
        Assert.True(run.Status == HttpStatusCode.OK, run.Text);

        Assert.Equal(before, await RowsAsync(host));
    }

    [Fact]
    public async Task The_refusal_says_view_only_in_one_fixed_body()
    {
        using var host = new TestHost();
        var viewerId = await MemberAsync(host, "viewer");
        await BudgetKit.GrantAsync(host.Services, viewerId, TestHost.DefaultBudgetId, canEdit: false);

        var response = await As(host, viewerId).PostAsJsonAsync($"/api/budgets/{TestHost.DefaultBudgetId}/category-groups", new { name = "Refused" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await ProblemBody.Read(response);
        Assert.Equal(("budget_view_only", "View only", "You can only view this budget."), (body.Str("code"), body.Str("title"), body.Str("detail")));
        Assert.False(string.IsNullOrEmpty(body.Str("traceId")));
        await host.WithDbAsync(async db => Assert.False(await db.Set<CategoryGroup>().AnyAsync(g => g.Name == "Refused")));
    }

    /// <summary>The rule on endpoints made for it, so it holds for a shape no endpoint has yet.</summary>
    [Theory]
    [InlineData(true, false, "GET")]
    [InlineData(true, false, "HEAD")]
    [InlineData(true, false, "GET", "HEAD")]
    [InlineData(false, false, "POST")]
    [InlineData(true, true, "POST")]
    [InlineData(false, false, "GET", "POST")]
    [InlineData(false, false, "HEAD", "DELETE")]
    [InlineData(false, false, "OPTIONS")]
    [InlineData(false, false)]
    public void Only_a_read_or_a_marked_endpoint_is_open_to_a_viewer(bool open, bool marked, params string[] methods)
    {
        object[] metadata = marked ? [new HttpMethodMetadata(methods), new OpenToViewersMetadata()] : [new HttpMethodMetadata(methods)];
        Assert.Equal(open, ViewerEndpoints.IsOpen(new Endpoint(null, new EndpointMetadataCollection(metadata), "made for this test")));
    }

    [Fact]
    public void An_endpoint_that_names_no_method_is_not_open_to_a_viewer()
    {
        Assert.False(ViewerEndpoints.IsOpen(new Endpoint(null, EndpointMetadataCollection.Empty, "made for this test")));
        Assert.False(ViewerEndpoints.IsOpen(null));
    }

    [Fact]
    public async Task Access_is_per_budget_and_no_access_is_still_the_same_404()
    {
        using var host = new TestHost();
        var tester = new TestApi(host.CreateClient());
        Guid looked = await BudgetKit.CreateBudgetAsync(tester.Client, "Looked at"), shared = await BudgetKit.CreateBudgetAsync(tester.Client, "Shared"),
            hidden = await BudgetKit.CreateBudgetAsync(tester.Client, "Not given");
        var memberId = await MemberAsync(host, "member");
        await BudgetKit.GrantAsync(host.Services, memberId, looked, canEdit: false);
        await BudgetKit.GrantAsync(host.Services, memberId, shared);
        var member = As(host, memberId);

        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(member, looked)).Status);
        IsViewOnly(await WriteAsync(member, looked));
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(member, shared)).Status);
        Assert.True((await WriteAsync(member, shared)).Succeeded);
        foreach (var none in new[] { hidden, Guid.NewGuid() })
        foreach (var answer in new[] { await ReadAsync(member, none), await WriteAsync(member, none) })
            Assert.Equal((HttpStatusCode.NotFound, BudgetAccessFilter.NotFoundCode), (answer.Status, answer.Code));
    }

    [Fact]
    public async Task An_administrator_with_a_view_only_row_may_write_until_they_are_demoted()
    {
        using var host = new TestHost();
        var personId = await BudgetKit.AddUserAsync(host.Services, "other.admin", isAdmin: true);
        await BudgetKit.GrantAsync(host.Services, personId, TestHost.DefaultBudgetId, canEdit: false);
        var person = As(host, personId);

        Assert.True((await WriteAsync(person, TestHost.DefaultBudgetId)).Succeeded);

        await host.WithDbAsync(async db =>
            Assert.Equal(1, await db.Set<User>().Where(u => u.Id == personId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsAdmin, false))));
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(person, TestHost.DefaultBudgetId)).Status);
        IsViewOnly(await WriteAsync(person, TestHost.DefaultBudgetId));
    }

    private static Task<Answer> ReadAsync(HttpClient client, Guid budget) => SendAsync(client, HttpMethod.Get, $"/api/budgets/{budget}/categories");

    private static Task<Answer> WriteAsync(HttpClient client, Guid budget) =>
        SendAsync(client, HttpMethod.Post, $"/api/budgets/{budget}/category-groups", $$"""{"name":"{{BudgetKit.Name("Group")}}"}""");

    [Fact]
    public async Task Reducing_access_refuses_the_next_request_undo_included_and_raising_it_allows_the_next()
    {
        using var host = new TestHost();
        var tester = new TestApi(host.CreateClient());
        var budget = TestHost.DefaultBudgetId;
        var admin = As(host, await BudgetKit.AddUserAsync(host.Services, "giving.admin", isAdmin: true, password: BudgetKit.Password));
        var memberId = await MemberAsync(host, "member");
        await BudgetKit.GrantAsync(host.Services, memberId, budget);
        var client = As(host, memberId);
        var member = new TestApi(client);
        var account = await tester.CreateAccount("Everyday");
        var made = await member.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -100, categoryId = await tester.Spending() });
        var undo = $"/api/budgets/{budget}/undo-steps/{made.GetProperty("undoStepId").GetGuid()}/undo";
        async Task GiveAsync(object access) => Assert.Equal(HttpStatusCode.OK,
            (await admin.PutAsJsonAsync($"/api/users/{memberId}/budgets", new { budgets = new[] { access }, currentPassword = BudgetKit.Password })).StatusCode);

        await GiveAsync(BudgetKit.View(budget));
        IsViewOnly(await SendAsync(client, HttpMethod.Post, undo));
        IsViewOnly(await WriteAsync(client, budget));
        Assert.Contains((await member.Transactions(account)).EnumerateArray(), t => t.Id() == made.Id());

        await GiveAsync(BudgetKit.Edit(budget));
        var undone = await SendAsync(client, HttpMethod.Post, undo);
        Assert.True(undone.Status == HttpStatusCode.OK, undone.Text);
        Assert.DoesNotContain((await member.Transactions(account)).EnumerateArray(), t => t.Id() == made.Id());
    }
}
