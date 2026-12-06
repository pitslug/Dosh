using System.Reflection;

namespace Budgeting.Api.Infrastructure;

/// <summary>
/// A slice of the API (accounts, sign-in, budget and so on). Each feature lives in its own folder,
/// registers its own services and maps its own endpoints. Program.cs finds every feature by reflection,
/// so adding a feature never means editing Program.cs.
/// </summary>
public interface IFeature
{
    /// <summary>Register services. Called once at start-up, before the app is built.</summary>
    void AddServices(IServiceCollection services, IConfiguration configuration);

    /// <summary>
    /// Map instance endpoints onto the <c>/api</c> group. The group requires a signed-in user by default;
    /// call <c>AllowAnonymous()</c> on anything that must be reachable before sign-in.
    /// </summary>
    void MapEndpoints(IEndpointRouteBuilder api);

    /// <summary>
    /// Map budget-data endpoints onto the <c>/api/budgets/{budgetId}</c> group (docs/SPEC.md 4.10). That group's
    /// <c>BudgetAccessFilter</c> has already checked the caller may see the budget and set <c>CurrentBudget</c> before
    /// any handler or feature filter runs. No handler binds <c>budgetId</c>; budget-scoped code reads <c>CurrentBudget</c>.
    /// </summary>
    void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
    }

    /// <summary>
    /// Map routes at the root, outside <c>/api</c>, onto the app itself (docs/PLAN-next.md, "Routes outside /api").
    /// Everything mapped here is anonymous and must say so with <c>AllowAnonymous()</c>. Map GET and HEAD together with
    /// <c>MapMethods</c>: the SPA fallback (<c>MapFallbackToFile("index.html")</c>) answers 200 with the web client for any
    /// method or path a root route does not take, so a HEAD left unmapped gets the web client, and a root route whose
    /// answer is "not found" writes its own 404 rather than falling through. Every pattern mapped here is on the allow-list
    /// in <c>PublicRoutesTests</c> and never takes a web client route.
    /// </summary>
    void MapPublicEndpoints(IEndpointRouteBuilder root)
    {
    }
}

public static class FeatureDiscovery
{
    public static IReadOnlyList<IFeature> FindAll() =>
        typeof(IFeature).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(IFeature).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .Select(t => (IFeature)Activator.CreateInstance(t)!)
            .ToList();
}
