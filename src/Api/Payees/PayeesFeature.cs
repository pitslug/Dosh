using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Payees;

public sealed record PayeeView(Guid Id, string Name, Guid? LastCategoryId);

public sealed class PayeesFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddScoped<PayeeDirectory>();

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("/payees").AddEndpointFilter<ApiErrorFilter>();
        group.MapGet("", (string? query, PayeeDirectory payees) => payees.SearchAsync(query));
    }
}

/// <summary>Finds, creates and searches remembered payees.</summary>
public sealed class PayeeDirectory(AppDbContext db)
{
    /// <summary>
    /// The payee with this name, ignoring case and spacing, created if it is new. A payee created earlier in
    /// the same unit of work is found too, so one import batch never creates the same payee twice.
    /// </summary>
    public async Task<Payee> FindOrCreateAsync(string name)
    {
        FieldLimits.Check(name.Trim(), FieldLimits.Name, "payeeName");
        var key = Payee.Normalise(name);
        var payee = db.Set<Payee>().Local.FirstOrDefault(p => p.NormalisedName == key)
            ?? await db.Set<Payee>().FirstOrDefaultAsync(p => p.NormalisedName == key);
        if (payee is not null) return payee;

        payee = new Payee { Name = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries)), NormalisedName = key };
        db.Add(payee);
        return payee;
    }

    /// <summary>Payees whose name contains the query: those that start with it first, then the rest, each by name.</summary>
    public async Task<List<PayeeView>> SearchAsync(string? query)
    {
        var key = Payee.Normalise(query ?? "");
        var matches = await db.Set<Payee>().Where(p => p.NormalisedName.Contains(key)).ToListAsync();
        return matches
            .OrderBy(p => p.NormalisedName.StartsWith(key, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(p => p.NormalisedName, StringComparer.Ordinal)
            .Select(p => new PayeeView(p.Id, p.Name, p.LastCategoryId))
            .ToList();
    }
}
