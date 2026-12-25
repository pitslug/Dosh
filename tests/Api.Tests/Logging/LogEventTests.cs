using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Import;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.Logging;

/// <summary>The events logged at information (docs/SPEC.md 6.1): ids and counts only.</summary>
public class LogEventTests
{
    private static async Task<Guid> MeAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.Id;

    [Fact]
    public async Task Password_sign_in_success_failure_throttling_and_sign_out_are_logged_by_user_id_or_address_only()
    {
        using var app = new LoggedApp(testAuth: false);
        var client = app.Client(cookies: true);
        await AuthTestKit.SetUpAdminAsync(client);
        var adminId = await MeAsync(client);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        var signedOut = Assert.Single(app.Logs.Where("Signed out"));
        Assert.Equal(adminId, signedOut["UserId"]);

        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthTestKit.Login(client, "mistyped.quokka", "wrong-password-1")).StatusCode);
        var failed = Assert.Single(app.Logs.Where("Password sign-in failed"));
        Assert.Equal(LogLevel.Information, failed.Level);
        Assert.False(string.IsNullOrEmpty((string?)failed["Address"]));

        Assert.Equal(HttpStatusCode.NoContent, (await AuthTestKit.Login(client, AuthTestKit.AdminUsername, AuthTestKit.AdminPassword)).StatusCode);
        // First set-up signs its person in too, so there are two.
        Assert.Equal([adminId, adminId], app.Logs.Where("Password sign-in succeeded").Select(l => l["UserId"]));

        HttpStatusCode last = default;
        for (var i = 0; i < LoginThrottle.MaxFailuresPerUsernameAndAddress + 1; i++)
            last = (await AuthTestKit.Login(client, "throttled.quokka", "wrong-password-2")).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        Assert.Single(app.Logs.Where("Password sign-in throttled"));

        Assert.DoesNotContain("quokka", app.Logs.Everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(AuthTestKit.AdminUsername, app.Logs.Everything, StringComparison.Ordinal);
        Assert.DoesNotContain("wrong-password", app.Logs.Everything, StringComparison.Ordinal);
    }

    [Fact]
    public async Task People_and_budget_changes_are_logged_with_ids_and_who_made_them()
    {
        using var app = new LoggedApp(testAuth: false);
        var admin = app.Client(cookies: true);
        await AuthTestKit.SetUpAdminAsync(admin);
        var adminId = await MeAsync(admin);

        var person = await AuthTestKit.CreateUserAsync(admin, "person.platypus", "platypus-likes-limes-1");
        var created = Assert.Single(app.Logs.Where("Person created"));
        Assert.Equal<(object?, object?)>((person, adminId), (created["UserId"], created["By"]));

        async Task Patch(object body) =>
            Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsJsonAsync($"/api/users/{person}", body)).StatusCode);
        await Patch(new { isAdmin = true, currentPassword = AuthTestKit.AdminPassword });
        await Patch(new { isAdmin = false });
        await Patch(new { isDisabled = true });
        await Patch(new { isDisabled = false, currentPassword = AuthTestKit.AdminPassword });
        await Patch(new { displayName = "Renamed Platypus" }); // a rename is not an event
        foreach (var text in new[] { "Person made admin", "Person no longer admin", "Person disabled", "Person re-enabled" })
        {
            var line = Assert.Single(app.Logs.Where(text));
            Assert.Equal<(object?, object?)>((person, adminId), (line["UserId"], line["By"]));
        }

        var budget = await admin.PostAsJsonAsync("/api/budgets", new { name = "Echidna Household" });
        Assert.Equal(HttpStatusCode.Created, budget.StatusCode);
        var budgetId = (await ProblemBody.Read(budget)).Id();
        var made = Assert.Single(app.Logs.Where("Budget created"));
        Assert.Equal<(object?, object?)>((budgetId, adminId), (made["BudgetId"], made["By"]));

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/users/{person}/budgets",
            new { budgets = new[] { BudgetKit.View(budgetId) }, currentPassword = AuthTestKit.AdminPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/users/{person}/budgets", new { budgets = new[] { BudgetKit.View(budgetId) } })).StatusCode); // no change, no event
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/users/{person}/budgets",
            new { budgets = new[] { BudgetKit.Edit(budgetId) }, currentPassword = AuthTestKit.AdminPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/users/{person}/budgets", new { budgets = Array.Empty<object>() })).StatusCode);
        var given = Assert.Single(app.Logs.Where("Budget given to person"));
        var taken = Assert.Single(app.Logs.Where("Budget taken from person"));
        Assert.Equal<(object?, object?, object?, object?)>((person, budgetId, "view", adminId), (given["UserId"], given["BudgetId"], given["Access"], given["By"]));
        var changed = Assert.Single(app.Logs.Where("Budget access changed"));
        Assert.Equal<(object?, object?, object?, object?)>((person, budgetId, "edit", adminId), (changed["UserId"], changed["BudgetId"], changed["Access"], changed["By"]));
        Assert.Equal<(object?, object?, object?)>((person, budgetId, adminId), (taken["UserId"], taken["BudgetId"], taken["By"]));

        var deleted = await admin.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/budgets/{budgetId}")
        {
            Content = JsonContent.Create(new { confirmName = "Echidna Household", currentPassword = AuthTestKit.AdminPassword }),
        });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Single(app.Logs.Records, r => (Guid?)r["BudgetId"] == budgetId && r.Text.Contains("deleted", StringComparison.Ordinal));

        Assert.DoesNotContain("Platypus", app.Logs.Everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Echidna", app.Logs.Everything, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_import_logs_plans_listed_previewed_applied_and_stopped_with_counts_and_codes_only()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();

        await app.Api.Ok(app.Post("plans", new { token = StubYnab.Token }));
        var preview = await app.PreviewOk();
        await app.Api.Ok(app.Apply(preview.Str("planHash")!));
        var bad = await app.Post("preview", new { token = "not a token", planId = app.X.PlanId });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        app.X.Tx("acct-everyday", -100, "1800-01-01", payee: "Stopped Payee Name");
        var stopped = await app.Preview();
        Assert.Equal(HttpStatusCode.Conflict, stopped.StatusCode);

        var records = app.Records;
        var listed = Assert.Single(records.Where("Import plans listed"));
        Assert.Equal(1, listed["Plans"]);
        var previewed = Assert.Single(records.Where("Import previewed"));
        var applied = Assert.Single(records.Where("Import applied"));
        foreach (var line in new[] { previewed, applied })
        {
            Assert.Equal(5, line["Accounts"]);
            Assert.Equal(preview.Count("categories", "created"), line["Categories"]);
            Assert.Equal(preview.Count("transactions", "created"), line["Creates"]);
            Assert.Equal((0, 0), (line["Updates"], line["Deletes"]));
            Assert.Equal(TestHost.TestUserId, line["By"]);
        }
        var refused = Assert.Single(records.Where("Import refused"));
        Assert.Equal(400, refused["Status"]);
        var stop = Assert.Single(records.Where("Import stopped"));
        Assert.Equal("import-stopped", stop["Code"]);
        Assert.DoesNotContain("Stopped Payee Name", records.Everything, StringComparison.Ordinal);
        Assert.DoesNotContain("Groceries", records.Everything, StringComparison.Ordinal);
        Assert.DoesNotContain("Everyday", records.Everything, StringComparison.Ordinal);
    }
}
