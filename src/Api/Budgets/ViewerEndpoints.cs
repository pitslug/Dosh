namespace Budgeting.Api.Budgets;

/// <summary>
/// On an endpoint that takes something other than GET but stores nothing, so someone who can only view the budget may use it.
/// Put there only by <see cref="ViewerEndpoints.OpenToViewers{TBuilder}"/>; the full list is in docs/SPEC.md 4.39.
/// </summary>
public sealed class OpenToViewersMetadata;

/// <summary>
/// Which budget-data endpoints someone who can only view a budget may use (docs/SPEC.md 4.39). Anything else is refused by
/// default, so a new write endpoint is refused without anyone remembering it. A GET must therefore write no budget data,
/// unless it is an administrator's only.
/// </summary>
public static class ViewerEndpoints
{
    public static TBuilder OpenToViewers<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new OpenToViewersMetadata());

    /// <summary>An endpoint that names at least one method, all of them GET or HEAD, or one that is marked.</summary>
    public static bool IsOpen(Endpoint? endpoint)
    {
        if (endpoint is null) return false;
        if (endpoint.Metadata.GetMetadata<OpenToViewersMetadata>() is not null) return true;
        return endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } methods
            && methods.All(m => HttpMethods.IsGet(m) || HttpMethods.IsHead(m));
    }
}
