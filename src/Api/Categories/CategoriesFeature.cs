using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Budgeting.Api.Categories;

public sealed class CategoriesFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<CategoryService>();
        services.AddScoped<CategoryNeedService>();
        services.AddScoped<CategoryMerge>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("").AddEndpointFilter<ApiErrorFilter>();

        group.MapGet("/categories", (CategoryService categories) => categories.TreeAsync());

        group.MapPost("/category-groups", (CategoryGroupInput input, CategoryService categories) => categories.CreateGroupAsync(input));
        // An order saved whole (docs/SPEC.md 4.32).
        group.MapPut("/category-groups/order", async (GroupOrderInput input, CategoryService categories) =>
        {
            await categories.OrderGroupsAsync(input);
            return Results.NoContent();
        });
        group.MapPut("/categories/order", async (CategoryOrderInput input, CategoryService categories) =>
        {
            await categories.OrderAsync(input);
            return Results.NoContent();
        });
        group.MapPatch("/category-groups/{id:guid}", (Guid id, CategoryGroupInput input, CategoryService categories) => categories.UpdateGroupAsync(id, input));
        group.MapDelete("/category-groups/{id:guid}", async (Guid id, CategoryService categories) =>
        {
            await categories.DeleteGroupAsync(id);
            return Results.NoContent();
        });

        group.MapPost("/categories", (CreateCategoryInput input, CategoryService categories) => categories.CreateAsync(input));
        // The suggested list (docs/SPEC.md 4.38): three groups and thirteen categories for a budget with none of its own.
        group.MapPost("/categories/starter", async (HttpContext http, CategoryService categories, CurrentBudget current) =>
        {
            var added = await categories.AddStarterAsync();
            AppEvents.StarterCategoriesAdded(AppEvents.Logger(http, AppEvents.BudgetCategory), current.Required, added.GroupCount, added.CategoryCount,
                AuthPrincipal.UserId(http.User));
            return added;
        });
        group.MapPatch("/categories/{id:guid}", async (Guid id, HttpRequest request, CategoryService categories) =>
            await categories.UpdateAsync(id, await PatchBody.ReadAsync<PatchCategoryInput>(request)));
        group.MapDelete("/categories/{id:guid}", async (Guid id, CategoryService categories) =>
        {
            await categories.DeleteAsync(id);
            return Results.NoContent();
        });

        // Merging one category into another (docs/SPEC.md 4.9, "Merging a category"): the preview runs the merge's rules and saves nothing.
        group.MapPost("/categories/{id:guid}/merge", (Guid id, MergeCategoryInput input, CategoryMerge merge) => merge.MergeAsync(id, input));
        group.MapPost("/categories/{id:guid}/merge/preview", (Guid id, MergeCategoryInput input, CategoryMerge merge) => merge.PreviewAsync(id, input));

        // A category's need, one read and one write in the need window's words (docs/SPEC.md 4.9, "A category's need").
        group.MapGet("/categories/{id:guid}/need", (Guid id, CategoryNeedService needs) => needs.GetAsync(id));
        group.MapPut("/categories/{id:guid}/need", ([FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] NeedInput? input,
            Guid id, CategoryNeedService needs) => needs.PutAsync(id, input));
        group.MapPost("/categories/{id:guid}/need/preview", ([FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] NeedInput? input,
            Guid id, CategoryNeedService needs) => needs.PreviewAsync(id, input));
    }
}
