using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Budgets;

/// <summary>The current budget, the query filter and the save rule (docs/SPEC.md 4.10).</summary>
public class CurrentBudgetTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private async Task<T> InScopeAsync<T>(Func<AppDbContext, CurrentBudget, Task<T>> action)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>(), scope.ServiceProvider.GetRequiredService<CurrentBudget>());
    }

    [Fact]
    public async Task Saving_budget_data_with_no_current_budget_throws_and_writes_nothing()
    {
        var name = BudgetKit.Name("Unsaved Cash");
        await Assert.ThrowsAsync<InvalidOperationException>(() => InScopeAsync<int>((db, _) =>
        {
            db.Add(new Account { Name = name, Group = AccountGroup.Cash });
            return db.SaveChangesAsync();
        }));
        await host.WithDbAsync(async db => Assert.False(await db.Set<Account>().IgnoreQueryFilters().AnyAsync(a => a.Name == name)));
    }

    [Fact]
    public void Setting_the_current_budget_twice_to_different_budgets_throws()
    {
        var current = new CurrentBudget();
        var first = Guid.NewGuid();
        current.Set(first);
        current.Set(first); // the same budget again is fine
        Assert.Throws<InvalidOperationException>(() => current.Set(Guid.NewGuid()));
        Assert.Equal(first, current.Id);
    }

    [Fact]
    public async Task A_query_with_no_current_budget_returns_nothing()
    {
        var id = await _api.CreateAccount(BudgetKit.Name("Visible Cash"));
        var unfiltered = await InScopeAsync((db, _) => db.Set<Account>().IgnoreQueryFilters().AnyAsync(a => a.Id == id));
        var withoutBudget = await InScopeAsync((db, _) => db.Set<Account>().AnyAsync(a => a.Id == id));
        var withBudget = await InScopeAsync((db, current) =>
        {
            current.Set(TestHost.DefaultBudgetId);
            return db.Set<Account>().AnyAsync(a => a.Id == id);
        });
        Assert.True(unfiltered);
        Assert.False(withoutBudget);
        Assert.True(withBudget);
    }

    [Fact]
    public async Task A_save_with_only_instance_rows_and_no_current_budget_succeeds()
    {
        var key = "test_" + Guid.NewGuid().ToString("N");
        var saved = await InScopeAsync((db, _) =>
        {
            db.Add(new Setting { Key = key, Value = "x" });
            return db.SaveChangesAsync();
        });
        Assert.Equal(1, saved);
    }

    [Fact]
    public async Task Deleting_a_budget_covers_every_budget_data_entity_in_the_model()
    {
        var owned = await InScopeAsync((db, _) => Task.FromResult(db.Model.GetEntityTypes()
            .Select(e => e.ClrType).Where(t => typeof(IBudgetOwned).IsAssignableFrom(t)).OrderBy(t => t.FullName).ToList()));
        Assert.Equal(26, owned.Count); // the thirteen of 4.10, PayeeName and PayeeRule (4.12), UndoStep (4.14), AllocationChange (4.6), CategoryAlias (4.9),
        // BankConnection, BankLink and BankFeedStart (4.18), BankMatch (4.19), LoanScenario (4.27), FileImportColumns (4.31), AssistantMark (4.42) and NeedSnooze (4.47)
        Assert.Equal(owned, Budgeting.Api.Budgets.BudgetRemoval.Deletes.OrderBy(t => t.FullName).ToList());
    }

    [Fact]
    public async Task Reading_the_settings_of_a_budget_deleted_meanwhile_answers_as_the_access_filter_does()
    {
        var problem = await Assert.ThrowsAsync<ApiProblem>(ReadSettingsOfMissingBudgetAsync);
        Assert.Equal((404, Budgeting.Api.Budgets.BudgetAccessFilter.NotFoundCode), (problem.Status, problem.Code));
    }

    private async Task<int> ReadSettingsOfMissingBudgetAsync()
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(Guid.NewGuid()); // as if it passed the filter, then the budget went
        await scope.ServiceProvider.GetRequiredService<Budgeting.Api.Settings.BudgetSettingsStore>().GetAsync();
        return 0;
    }

    [Fact]
    public async Task A_row_of_another_budget_cannot_be_added_or_moved_to_another_budget()
    {
        var other = await BudgetKit.CreateBudgetAsync(_api.Client, BudgetKit.Name("Other"));
        var name = BudgetKit.Name("Foreign Cash");
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.WithDbAsync(async db =>
        {
            db.Add(new Account { Name = name, Group = AccountGroup.Cash, BudgetId = other });
            await db.SaveChangesAsync();
        }));

        var id = await _api.CreateAccount(BudgetKit.Name("Staying Cash"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.WithDbAsync(async db =>
        {
            var account = await db.Set<Account>().SingleAsync(a => a.Id == id);
            account.BudgetId = other;
            await db.SaveChangesAsync();
        }));
        await host.WithDbAsync(async db => Assert.Equal(TestHost.DefaultBudgetId,
            (await db.Set<Account>().IgnoreQueryFilters().SingleAsync(a => a.Id == id)).BudgetId));
    }
}
