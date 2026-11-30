using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Budgeting.Api.Categories;

public sealed class CategoriesFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddScoped<CategoryService>();

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("").AddEndpointFilter<ApiErrorFilter>();

        group.MapGet("/categories", (CategoryService categories) => categories.TreeAsync());

        group.MapPost("/category-groups", (CategoryGroupInput input, CategoryService categories) => categories.CreateGroupAsync(input));
        group.MapPatch("/category-groups/{id:guid}", (Guid id, CategoryGroupInput input, CategoryService categories) => categories.UpdateGroupAsync(id, input));

        group.MapPost("/categories", (CreateCategoryInput input, CategoryService categories) => categories.CreateAsync(input));
        group.MapPatch("/categories/{id:guid}", async (Guid id, HttpRequest request, CategoryService categories) =>
            await categories.UpdateAsync(id, await PatchBody.ReadAsync<PatchCategoryInput>(request)));
        group.MapDelete("/categories/{id:guid}", async (Guid id, CategoryService categories) =>
        {
            await categories.DeleteAsync(id);
            return Results.NoContent();
        });

        group.MapPut("/categories/{id:guid}/need", async (Guid id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] NeedInput? input, CategoryService categories) =>
        {
            await categories.SetNeedAsync(id, input);
            return Results.NoContent();
        });
    }
}
