using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Auth;

/// <summary>
/// Adds, reconfigures or removes the OIDC scheme at run time, so a change saved in the app takes effect without a
/// restart. Dropping the cached options also drops the cached discovery document and key set, because both
/// belong to the options instance; the next request builds them again from the current settings.
/// </summary>
public sealed class OidcSchemeManager(IAuthenticationSchemeProvider schemes, IOptionsMonitorCache<OpenIdConnectOptions> optionsCache)
{
    private readonly object _lock = new();

    /// <summary>
    /// Reads the settings again and applies them, as one step under this manager's lock, so two of these at once can
    /// never leave the scheme built from an older snapshot than the one in use. Every reload after a change uses this.
    /// </summary>
    public SignInSnapshot ReloadAndApply(SignInSettingsService settings)
    {
        lock (_lock)
        {
            var current = settings.Reload();
            Apply(current);
            return current;
        }
    }

    public void Apply(SignInSnapshot settings)
    {
        lock (_lock)
        {
            optionsCache.TryRemove(AuthNames.OidcScheme);
            var registered = schemes.GetSchemeAsync(AuthNames.OidcScheme).GetAwaiter().GetResult() is not null;
            if (settings.OidcEnabled && !registered)
                schemes.TryAddScheme(new AuthenticationScheme(AuthNames.OidcScheme, settings.Label.Value, typeof(OpenIdConnectHandler)));
            else if (!settings.OidcEnabled && registered)
                schemes.RemoveScheme(AuthNames.OidcScheme);
        }
    }
}
