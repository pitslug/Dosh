using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using BudgetRow = Budgeting.Api.Budgets.Budget;

namespace Budgeting.Api.Settings;

public sealed record BudgetSettings(DayOfWeek WeekCountWeekday);

public sealed record BudgetSettingsInput(DayOfWeek? WeekCountWeekday);

public sealed class SettingsFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddScoped<BudgetSettingsStore>();

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("/settings").AddEndpointFilter<ApiErrorFilter>();
        group.MapGet("", (BudgetSettingsStore store) => store.GetAsync());
        group.MapPut("", (BudgetSettingsInput input, BudgetSettingsStore store) => store.SetAsync(input));
    }
}

/// <summary>The current budget's settings, kept on its budget row (docs/SPEC.md 4.10).</summary>
public sealed class BudgetSettingsStore(AppDbContext db, CurrentBudget current)
{
    /// <summary>Weekly and fortnightly needs count how many times this weekday falls in a month (SPEC 2.2).</summary>
    public const DayOfWeek DefaultWeekCountWeekday = DayOfWeek.Friday;

    public async Task<BudgetSettings> GetAsync()
    {
        var id = current.Required;
        // A request that passed the access filter can still lose a race with the budget's deletion: answer as the filter would.
        var weekday = await db.Set<BudgetRow>().Where(b => b.Id == id).Select(b => (DayOfWeek?)b.WeekCountWeekday).SingleOrDefaultAsync()
            ?? throw ApiProblem.BudgetNotFound();
        return new BudgetSettings(weekday);
    }

    public async Task<BudgetSettings> SetAsync(BudgetSettingsInput input)
    {
        var weekday = input.WeekCountWeekday ?? throw ApiProblem.BadInput("weekCountWeekday is required, for example friday.");
        var id = current.Required;
        var budget = await db.Set<BudgetRow>().SingleAsync(b => b.Id == id);
        budget.WeekCountWeekday = weekday;
        await db.SaveChangesAsync();
        return new BudgetSettings(weekday);
    }
}
