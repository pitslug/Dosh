using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Budgeting.Api.Auth;

/// <summary>
/// Wraps the OIDC handler's discovery document source so every document it hands out, including after each
/// refresh, names exactly the configured issuer. The handler trusts the discovery document's issuer when it
/// validates tokens, so without this a provider someone controls could publish the real provider's issuer.
/// </summary>
public sealed class PinnedIssuerConfigurationManager(IConfigurationManager<OpenIdConnectConfiguration> inner, string issuer)
    : IConfigurationManager<OpenIdConnectConfiguration>
{
    public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel)
    {
        var configuration = await inner.GetConfigurationAsync(cancel);
        if (!string.Equals(configuration.Issuer, issuer, StringComparison.Ordinal))
            throw new IssuerMismatchException();
        return configuration;
    }

    public void RequestRefresh() => inner.RequestRefresh();
}

/// <summary>The discovery document named a different issuer. Carries nothing from the provider.</summary>
public sealed class IssuerMismatchException() : Exception("The provider's discovery document names a different issuer from the configured one.");

/// <summary>
/// Runs after the framework's own post-configuration (which builds the discovery source) and pins the issuer:
/// the discovery source is wrapped and tokens are accepted only with <c>iss</c> equal to the configured issuer.
/// Applies however the issuer was configured, environment included.
/// </summary>
public sealed class PinIssuerPostConfigure : IPostConfigureOptions<OpenIdConnectOptions>
{
    public void PostConfigure(string? name, OpenIdConnectOptions options)
    {
        if (name != AuthNames.OidcScheme) return;
        // Fail closed: without an issuer and a discovery source there is nothing to pin, so the scheme must not run.
        if (string.IsNullOrEmpty(options.Authority) || options.ConfigurationManager is null)
            throw new InvalidOperationException("Single sign-on cannot start: the issuer cannot be pinned because no issuer or discovery source is configured.");
        if (options.ConfigurationManager is not PinnedIssuerConfigurationManager)
            options.ConfigurationManager = new PinnedIssuerConfigurationManager(options.ConfigurationManager, options.Authority);
        options.TokenValidationParameters.ValidateIssuer = true;
        options.TokenValidationParameters.ValidIssuer = options.Authority;
        options.TokenValidationParameters.ValidIssuers = [options.Authority];
    }
}
