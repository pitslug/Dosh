using Budgeting.Api.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Auth;

/// <summary>
/// Sign-in: the session cookie, password sign-in, generic OIDC, first-run setup and user management.
/// Every setting is read through <see cref="AuthSettings"/> options when first needed, never while services are
/// being registered, so the test host and secret files can supply them.
/// </summary>
public sealed class AuthFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AuthSettings>().Configure<IConfiguration>((settings, config) => settings.Load(config));

        // The cookie is the default scheme. The default authorisation policy is left as Program.cs made it
        // ("an authenticated user", no named scheme), so the test host can substitute its own scheme.
        services.AddAuthentication(o => o.DefaultScheme = AuthNames.CookieScheme)
            .AddCookie(AuthNames.CookieScheme, CookieSetup.Configure);

        // OIDC is registered as a scheme only when it is configured; with it unset, password sign-in works alone.
        services.AddOptions<AuthenticationOptions>().Configure<IOptions<AuthSettings>>(OidcSetup.AddSchemeWhenEnabled);
        services.TryAddTransient<OpenIdConnectHandler>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<OpenIdConnectOptions>, OpenIdConnectPostConfigureOptions>());
        services.AddOptions<OpenIdConnectOptions>(AuthNames.OidcScheme)
            .Configure<IOptions<AuthSettings>>((o, s) => OidcSetup.Configure(o, s.Value));

        services.AddAuthorizationBuilder()
            .AddPolicy(AuthNames.AdminPolicy, p => p.RequireAuthenticatedUser().RequireRole(AuthNames.AdminRole));

        services.AddDataProtection().SetApplicationName(DataProtectionSetup.ApplicationName);
        services.AddOptions<KeyManagementOptions>()
            .Configure<IOptions<AuthSettings>, ILoggerFactory>((o, s, logging) => DataProtectionSetup.Configure(o, s.Value, logging));

        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<AuthSettings>>((o, s) => ForwardedHeadersSetup.Configure(o, s.Value));
        services.AddTransient<IStartupFilter, ForwardedHeadersStartupFilter>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<PasswordHasher>();
        services.AddSingleton(_ => new PasswordHashingGate());
        services.AddSingleton<LoginThrottle>();
        services.AddScoped<FirstUserSetup>();
        services.AddScoped<OidcAccountService>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        AuthEndpoints.Map(api);
        UserEndpoints.Map(api);
    }
}
