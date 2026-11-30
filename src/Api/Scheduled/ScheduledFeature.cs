using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.Scheduled;

public sealed class ScheduledFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddDefaultClock();
        services.AddScoped<ScheduledItemService>();
        services.AddScoped<OccurrenceMatcher>();
        services.AddScoped<ExpectedOccurrences>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("/scheduled-items").AddEndpointFilter<ApiErrorFilter>();

        group.MapGet("", (ScheduledItemService items) => items.ListAsync());
        group.MapPost("", (ScheduledItemInput input, ScheduledItemService items) => items.CreateAsync(input));
        group.MapPost("/preview", (SchedulePreviewInput input) => SchedulePreviewer.Preview(input));
        group.MapPatch("/{id:guid}", async (Guid id, HttpRequest request, ScheduledItemService items) =>
            await items.UpdateAsync(id, await PatchBody.ReadAsync<ScheduledItemInput>(request)));
        group.MapDelete("/{id:guid}", async (Guid id, ScheduledItemService items) =>
        {
            await items.DeleteAsync(id);
            return Results.NoContent();
        });
    }
}
