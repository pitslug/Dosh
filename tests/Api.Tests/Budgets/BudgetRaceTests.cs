using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Budgets;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Budgets;

/// <summary>
/// A request that loses a race with a budget's deletion answers 404 or 409, never 500. The two requests are
/// interleaved by hand: the deletion runs at the moment the other request starts to save, after all its checks.
/// </summary>
public class BudgetRaceTests
{
    /// <summary>Runs <c>race</c> once, the first time a save matches <c>when</c>, before that save reaches the database.</summary>
    private sealed class RaceBeforeSave : SaveChangesInterceptor
    {
        public Func<DbContext, bool> When { get; set; } = _ => false;
        public Func<Task>? Race { get; set; }
        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!Ran && Race is not null && eventData.Context is { } context && When(context))
            {
                Ran = true;
                await Race();
            }
            return result;
        }
    }

    private static (TestHost Host, RaceBeforeSave Race) NewHost()
    {
        var race = new RaceBeforeSave();
        var host = new TestHost();
        host.Interceptors.Add(race);
        return (host, race);
    }

    /// <summary>Deletes the budget row straight from the database, as a concurrent deletion would finish.</summary>
    private static Func<Task> DeleteBudgetRow(TestHost host, Guid budgetId) => async () =>
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.Set<Budgeting.Api.Budgets.Budget>().Where(b => b.Id == budgetId).ExecuteDeleteAsync());
    };

    [Fact]
    public async Task Creating_an_invite_while_its_budget_is_deleted_asks_to_try_again()
    {
        var (host, race) = NewHost();
        using var _ = host;
        var api = new TestApi(host.CreateClient());
        var budget = await BudgetKit.CreateBudgetAsync(api.Client, "Vanishing");
        var adminId = await BudgetKit.AddUserAsync(host.Services, "inviting.admin", isAdmin: true, password: BudgetKit.Password);
        race.When = db => db.ChangeTracker.Entries<InviteBudget>().Any(e => e.State == EntityState.Added);
        race.Race = DeleteBudgetRow(host, budget);

        var response = await TestHost.As(host.CreateClient(), adminId).PostAsJsonAsync("/api/users/invites",
            new { displayName = "New Person", isAdmin = false, currentPassword = BudgetKit.Password, budgets = new[] { BudgetKit.Edit(budget) } });

        Assert.True(race.Ran);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        await host.WithDbAsync(async db => Assert.False(await db.Set<Invite>().AnyAsync(i => i.DisplayName == "New Person")));
    }

    [Fact]
    public async Task Changing_a_persons_access_while_it_is_taken_away_asks_to_try_again()
    {
        var (host, race) = NewHost();
        using var _ = host;
        var api = new TestApi(host.CreateClient());
        var budget = await BudgetKit.CreateBudgetAsync(api.Client, "Contested");
        var member = await BudgetKit.AddUserAsync(host.Services, "contested.member");
        await BudgetKit.GrantAsync(host.Services, member, budget);
        race.When = db => db.ChangeTracker.Entries<BudgetAccess>().Any(e => e.State == EntityState.Modified);
        race.Race = async () =>
        {
            await using var scope = host.Services.CreateAsyncScope();
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<BudgetAccess>().Where(a => a.UserId == member).ExecuteDeleteAsync());
        };

        var response = await api.Client.PutAsJsonAsync($"/api/users/{member}/budgets", new { budgets = new[] { BudgetKit.View(budget) } });

        Assert.True(race.Ran);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        await host.WithDbAsync(async db => Assert.False(await db.Set<BudgetAccess>().AnyAsync(a => a.UserId == member)));
    }

    [Fact]
    public async Task Renaming_a_budget_while_it_is_deleted_answers_that_there_is_no_such_budget()
    {
        var (host, race) = NewHost();
        using var _ = host;
        var api = new TestApi(host.CreateClient());
        var budget = await BudgetKit.CreateBudgetAsync(api.Client, "Renamed Away");
        race.When = db => db.ChangeTracker.Entries<Budgeting.Api.Budgets.Budget>().Any(e => e.State == EntityState.Modified);
        race.Race = DeleteBudgetRow(host, budget);

        var response = await api.Client.PatchAsJsonAsync($"/api/budgets/{budget}", new { name = "New Name" });

        Assert.True(race.Ran);
        await TestApi.Problem(response, HttpStatusCode.NotFound);
    }
}
