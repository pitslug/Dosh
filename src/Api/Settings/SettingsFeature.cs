using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Settings;

public sealed record BudgetSettings(DayOfWeek WeekCountWeekday);

public sealed record BudgetSettingsInput(DayOfWeek? WeekCountWeekday);

public sealed class SettingsFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddScoped<BudgetSettingsStore>();

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/settings").AddEndpointFilter<ApiErrorFilter>();
        group.MapGet("", (BudgetSettingsStore store) => store.GetAsync());
        group.MapPut("", (BudgetSettingsInput input, BudgetSettingsStore store) => store.SetAsync(input));
    }
}

/// <summary>The household's budget settings, kept in the shared Setting table.</summary>
public sealed class BudgetSettingsStore(AppDbContext db)
{
    /// <summary>Weekly needs count how many times this weekday falls in a month (SPEC 2.2).</summary>
    public const DayOfWeek DefaultWeekCountWeekday = DayOfWeek.Friday;

    public async Task<BudgetSettings> GetAsync()
    {
        var stored = await db.Set<Setting>().Where(s => s.Key == SettingKeys.WeekCountWeekday).Select(s => s.Value).FirstOrDefaultAsync();
        var weekday = Enum.TryParse<DayOfWeek>(stored, ignoreCase: true, out var parsed) ? parsed : DefaultWeekCountWeekday;
        return new BudgetSettings(weekday);
    }

    public async Task<BudgetSettings> SetAsync(BudgetSettingsInput input)
    {
        var weekday = input.WeekCountWeekday ?? throw ApiProblem.BadInput("weekCountWeekday is required, for example friday.");
        var setting = await db.Set<Setting>().FirstOrDefaultAsync(s => s.Key == SettingKeys.WeekCountWeekday);
        if (setting is null)
        {
            setting = new Setting { Key = SettingKeys.WeekCountWeekday, Value = "" };
            db.Add(setting);
        }
        setting.Value = weekday.ToString().ToLowerInvariant();
        await db.SaveChangesAsync();
        return new BudgetSettings(weekday);
    }
}
