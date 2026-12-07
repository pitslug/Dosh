using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;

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

        // Step 2's protocol client (docs/SPEC.md 4.18). The addresses are read once, at start-up (BankFeedStartup), so a bad
        // value stops it; every request to openfeed gets its handler from the factory, which tests replace.
        services.AddSingleton(sp => BankFeedOptions.Read(sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<ILoggerFactory>().CreateLogger(StartupSummary.Category)));
        services.AddSingleton<BankFeedHttpHandlerFactory>();
        services.AddSingleton<DpopNonces>();
        services.AddSingleton<OpenfeedDiscoveryCache>();
        services.AddScoped<OpenfeedClient>();
        services.AddSingleton<BankFeedTokens>();
        services.AddHostedService<BankFeedStartup>();

        // Pulling (docs/SPEC.md 4.18 "Pulling"): the lock per connection, the puller, and the schedule that runs it.
        services.AddSingleton<BankFeedLocks>();
        services.AddScoped<BankFeedPuller>();

        // Linking (docs/SPEC.md 4.18 "Link"): used by the link endpoints and by POST /accounts with a bank link.
        services.AddScoped<BankLinking>();
        services.AddHostedService<BankFeedSchedule>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api) => BankFeedEndpoints.Map(api);

    /// <summary>Step 2's budget data (docs/SPEC.md 4.18): connections, the connect flow, the consent return, Sync now, the bank accounts list, Link and Unlink.</summary>
    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        BankFeedConnectEndpoints.Map(budget);
        BankFeedSyncEndpoint.Map(budget);
        BankFeedLinkEndpoints.Map(budget);
    }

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

    /// <summary>openfeed's OAuth client ID for this instance (<c>app-</c> and a lower-case UUID; <see cref="BankFeedIds.IsClientId"/>).</summary>
    public const string ClientId = "bank_feed_client_id";

    /// <summary>openfeed's App ID for this instance (a lower-case UUID; <see cref="BankFeedIds.IsAppId"/>), sent to the consent screen.</summary>
    public const string AppId = "bank_feed_app_id";
}

/// <summary>Resolves <see cref="BankFeedOptions"/> once at start-up, so a bad address setting stops it before any request.</summary>
public sealed class BankFeedStartup(IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = services.GetRequiredService<BankFeedOptions>();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
