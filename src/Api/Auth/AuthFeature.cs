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
/// Sign-in: the session cookie, password sign-in, generic OIDC, first-run setup, user management and the sign-in
/// settings an admin can change in the app. Settings that can come from the environment or the database are read
/// only through <see cref="SignInSettingsService"/>; nothing is captured while services are being registered.
/// </summary>
public sealed class AuthFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AuthSettings>().Configure<IConfiguration>((settings, config) => settings.Load(config));
        services.AddSingleton<SignInSettingsService>();

        // The cookie is the default scheme. The default authorisation policy is left as Program.cs made it
        // ("an authenticated user", no named scheme), so the test host can substitute its own scheme.
        services.AddAuthentication(o => o.DefaultScheme = AuthNames.CookieScheme)
            .AddCookie(AuthNames.CookieScheme, CookieSetup.Configure);

        // OIDC is registered as a scheme only when it is configured. At start-up that happens here; after a change
        // saved in the app, OidcSchemeManager adds, reconfigures or removes it without a restart.
        services.AddOptions<AuthenticationOptions>().Configure<SignInSettingsService>(OidcSetup.AddSchemeWhenEnabled);
        services.TryAddTransient<OpenIdConnectHandler>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<OpenIdConnectOptions>, OpenIdConnectPostConfigureOptions>());
        // Registered after the framework's post-configuration, so it wraps the discovery source that one builds.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<OpenIdConnectOptions>, PinIssuerPostConfigure>());
        services.AddOptions<OpenIdConnectOptions>(AuthNames.OidcScheme)
            .Configure<SignInSettingsService, OidcHttpHandlerFactory>((o, s, handlers) => OidcSetup.Configure(o, s.Current, handlers));
        services.AddSingleton<OidcSchemeManager>();
        services.AddSingleton<OidcHttpHandlerFactory>();
        services.AddSingleton<OidcDiscoveryProbe>();

        // The framework's OIDC handler logs provider error messages; those must never reach the log.
        services.Configure<LoggerFilterOptions>(o =>
            o.Rules.Add(new LoggerFilterRule(null, "Microsoft.AspNetCore.Authentication.OpenIdConnect", LogLevel.None, null)));

        services.AddAuthorizationBuilder()
            .AddPolicy(AuthNames.AdminPolicy, p => p.RequireAuthenticatedUser().RequireRole(AuthNames.AdminRole));

        var dataProtection = services.AddDataProtection().SetApplicationName(DataProtectionSetup.ApplicationName);
        // On Windows the key files are also encrypted for the current user (docs/SPEC.md 4.33); where they are kept is unchanged.
        if (OperatingSystem.IsWindows()) dataProtection.ProtectKeysWithDpapi();
        services.AddSingleton<KeyStorageState>();
        services.AddSingleton<IConfigureOptions<KeyManagementOptions>, DataProtectionSetup>();
        services.AddSingleton<KeyStorageStatus>();

        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<AuthSettings>>((o, s) => ForwardedHeadersSetup.Configure(o, s.Value));
        services.AddTransient<IStartupFilter, ForwardedHeadersStartupFilter>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<SessionStore>();
        services.AddSingleton<PasswordHasher>();
        services.AddSingleton(_ => new PasswordHashingGate());
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<FreshSignIn>();
        services.AddSingleton<CodeThrottle>(); // by person: its counts limit only wrong codes, never a password
        services.AddSingleton<SecondFactorService>();
        services.AddSingleton<InviteThrottle>(); // its own counters: invite traffic never limits signing in
        services.AddSingleton<AppSignInCodes>(); // in memory only: a restart forgets every code
        services.AddSingleton<AppSignInHolds>(); // codes waiting for the browser's yes, in memory as the codes are
        services.AddSingleton<ProbeThrottle>(); // its own counter: the issuer test call limits nothing else
        services.AddScoped<SettingsVersionHold>(); // one per request: the single-sign-on callback's save holds the settings version
        services.AddScoped<InviteService>();
        services.AddScoped<FirstUserSetup>();
        services.AddScoped<OidcAccountService>();
        services.AddScoped<OidcLinkService>();
        services.AddScoped<OidcReauthService>();
        services.AddScoped<RecoveryFile>();
        services.AddHostedService<SignInStartup>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        AuthEndpoints.Map(api);
        UserEndpoints.Map(api);
        SignInSettingsEndpoints.Map(api);
        SignInIconEndpoints.Map(api);
        OidcLinkEndpoints.Map(api);
        InviteEndpoints.Map(api);
        SecondFactorEndpoints.Map(api);
    }

    /// <summary>The phone app's confirm page (docs/SPEC.md 4.41), outside <c>/api</c> so its plain form can post.</summary>
    public void MapPublicEndpoints(IEndpointRouteBuilder root) => AppSignInConfirm.Map(root);
}
