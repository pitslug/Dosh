using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// Bank feed, step 1 (docs/SPEC.md 4.17): what openfeed's developer portal asks for before this instance can be registered
/// as an app. An admin fills in who runs the instance (published as the privacy notice at <c>/privacy</c>) and makes the
/// instance's signing keys (the client key's public half published at <c>/.well-known/jwks.json</c>; the DPoP key never).
/// Everything here is an instance setting (<see cref="Data.Setting"/> rows), not budget data, so none of it is under
/// <c>/api/budgets/{budgetId}</c> and <c>IsolationSweepTests</c> has no case for it. The database is the only state: the
/// two anonymous routes read their rows on every hit, and <see cref="BankFeedKeys"/> only memoises what a stored value
/// yields.
/// </summary>
public sealed class BankFeedFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<BankFeedKeys>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api) => BankFeedEndpoints.Map(api);

    public void MapPublicEndpoints(IEndpointRouteBuilder root) => BankFeedPublicEndpoints.Map(root);
}

/// <summary>The instance-wide <see cref="Data.Setting"/> rows the bank feed keeps. No migration: settings are key-value rows.</summary>
public static class BankFeedSettingKeys
{
    /// <summary>Who runs this instance, as typed by an admin (trimmed, 1 to 100 characters).</summary>
    public const string OperatorName = "operator_name";

    /// <summary>Their contact email (trimmed, at most 254 characters).</summary>
    public const string OperatorContact = "operator_contact";

    /// <summary>The client authentication key: RSA 2048 PKCS#8, protected by <see cref="BankFeedKeys.Protector"/>, base64url.</summary>
    public const string ClientKey = "bank_feed_client_key";

    /// <summary>The DPoP key, stored as <see cref="ClientKey"/> is and never published.</summary>
    public const string DpopKey = "bank_feed_dpop_key";
}
