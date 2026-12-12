using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Valuations;

public sealed record ValuationView(Guid Id, DateOnly Date, long AmountCents);

public sealed record ValuationInput(DateOnly? Date, long? AmountCents);

public sealed class ValuationsFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddScoped<ValuationService>();

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("").AddEndpointFilter<ApiErrorFilter>();
        group.MapGet("/accounts/{id:guid}/valuations", (Guid id, ValuationService valuations) => valuations.ListAsync(id));
        group.MapPost("/accounts/{id:guid}/valuations", (Guid id, ValuationInput input, ValuationService valuations) => valuations.AddAsync(id, input));
        group.MapDelete("/valuations/{id:guid}", async (Guid id, ValuationService valuations) =>
        {
            await valuations.DeleteAsync(id);
            return Results.NoContent();
        });
    }
}

/// <summary>
/// A tracking account's value over time (SPEC 4.8). Only tracking accounts hold valuations, and the last one is
/// never deleted, because the latest valuation is the account's balance.
/// </summary>
public sealed class ValuationService(AppDbContext db)
{
    /// <summary>Newest first.</summary>
    public async Task<List<ValuationView>> ListAsync(Guid accountId)
    {
        await RequireTrackingAsync(accountId);
        var rows = await db.Set<Valuation>().AsNoTracking().Where(v => v.AccountId == accountId).ToListAsync();
        return rows.OrderByDescending(v => v.Date).ThenByDescending(v => v.Id).Select(View).ToList();
    }

    public async Task<ValuationView> AddAsync(Guid accountId, ValuationInput input)
    {
        await RequireTrackingAsync(accountId);
        var valuation = new Valuation
        {
            AccountId = accountId,
            Date = DateBounds.Check(input.Date ?? throw ApiProblem.BadInput("date is required."), "date"),
            AmountCents = AmountBounds.Require(input.AmountCents ?? throw ApiProblem.BadInput("amountCents is required."), "The value"),
        };
        db.Add(valuation);
        await db.SaveChangesAsync();
        return View(valuation);
    }

    public async Task DeleteAsync(Guid id)
    {
        var valuation = await db.Set<Valuation>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no valuation with id {id}.");
        if (!await db.Set<Valuation>().AnyAsync(v => v.AccountId == valuation.AccountId && v.Id != id))
            throw ApiProblem.Conflict("This is the account's only valuation, and its value comes from it. Add another before deleting this one.");
        db.Remove(valuation);
        await db.SaveChangesAsync();
    }

    private async Task RequireTrackingAsync(Guid accountId)
    {
        var account = await db.Set<Account>().FindAsync(accountId) ?? throw ApiProblem.NotFound($"There is no account with id {accountId}.");
        if (account.Group != AccountGroup.Tracking)
            throw ApiProblem.Conflict($"{account.Name} is not a tracking account. Only tracking accounts hold valuations.");
    }

    private static ValuationView View(Valuation v) => new(v.Id, v.Date, v.AmountCents);
}
