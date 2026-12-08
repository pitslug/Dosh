using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.Payees;

public sealed class PayeesFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<PayeeDirectory>();
        services.AddScoped<PayeeService>();
        services.AddHostedService<ProvisionalPayeesStartup>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    /// <summary>docs/SPEC.md 4.4 and 4.12. No handler binds <c>budgetId</c>: the budget is the request's <c>CurrentBudget</c>.</summary>
    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("/payees").AddEndpointFilter<ApiErrorFilter>();
        group.MapGet("", (string? query, PayeeDirectory payees) => payees.SearchAsync(query));
        group.MapGet("/all", (PayeeService payees) => payees.AllAsync());
        group.MapPatch("/{id:guid}", async (Guid id, HttpRequest request, PayeeService payees) =>
            await payees.UpdateAsync(id, await PatchBody.ReadAsync<PatchPayeeInput>(request)));
        group.MapPost("/delete-unused", (DeleteUnusedInput? input, PayeeService payees) => payees.DeleteUnusedAsync(input));
        group.MapPost("/{id:guid}/merge", (Guid id, MergePayeeInput input, PayeeService payees) => payees.MergeAsync(id, input));
        group.MapDelete("/{id:guid}", async (Guid id, PayeeService payees) =>
        {
            await payees.DeleteAsync(id);
            return Results.NoContent();
        });
        group.MapDelete("/{id:guid}/names/{nameId:guid}", (Guid id, Guid nameId, PayeeService payees) => payees.RemoveNameAsync(id, nameId));
        // Payee rules (docs/SPEC.md 4.12, "Payee rules", "Payees window").
        group.MapPost("/{id:guid}/rules", (Guid id, AddPayeeRuleInput input, PayeeService payees) => payees.AddRuleAsync(id, input));
        var rules = budget.MapGroup("/payee-rules").AddEndpointFilter<ApiErrorFilter>();
        rules.MapPatch("/{id:guid}", async (Guid id, HttpRequest request, PayeeService payees) =>
            await payees.UpdateRuleAsync(id, await PatchBody.ReadAsync<PatchPayeeRuleInput>(request)));
        rules.MapDelete("/{id:guid}", async (Guid id, PayeeService payees) =>
        {
            await payees.DeleteRuleAsync(id);
            return Results.NoContent();
        });
    }
}
