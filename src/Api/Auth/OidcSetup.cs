using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Budgeting.Api.Auth;

/// <summary>
/// Generic OpenID Connect: authorisation code flow with PKCE against <c>OIDC_ISSUER</c>, using only standard
/// protocol behaviour and standard claims. No identity provider is named or special-cased here.
/// </summary>
public static class OidcSetup
{
    /// <summary>Codes passed to the web client's sign-in page as <c>/login?error=...</c>. Never free text, so a crafted link cannot put words on the page.</summary>
    public const string ErrorNoAccount = "oidc_no_account";
    public const string ErrorDisabled = "oidc_disabled";
    public const string ErrorFailed = "oidc_failed";
    public const string ErrorSetupRequired = "oidc_setup_required";

    public static string ErrorCodeFor(OidcRefusal refusal) => refusal switch
    {
        OidcRefusal.Disabled => ErrorDisabled,
        OidcRefusal.SetupRequired => ErrorSetupRequired,
        _ => ErrorNoAccount,
    };

    public static void Configure(OpenIdConnectOptions options, AuthSettings settings)
    {
        options.Authority = settings.OidcIssuer;
        options.ClientId = settings.OidcClientId;
        options.ClientSecret = settings.OidcClientSecret;
        options.ResponseType = OpenIdConnectResponseType.Code;
        options.UsePkce = true;
        options.CallbackPath = AuthNames.OidcCallbackPath;
        options.SignInScheme = AuthNames.CookieScheme;
        options.SaveTokens = false;                       // tokens are not kept in the session
        options.MapInboundClaims = false;                 // keep the standard claim names ("sub", "name", ...)
        options.GetClaimsFromUserInfoEndpoint = false;

        options.Scope.Clear();
        foreach (var scope in settings.OidcScopes.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            options.Scope.Add(scope);
        if (!options.Scope.Contains(OpenIdConnectScope.OpenId)) options.Scope.Add(OpenIdConnectScope.OpenId);

        options.Events.OnTokenValidated = OnTokenValidatedAsync;
        options.Events.OnRemoteFailure = OnRemoteFailure;
    }

    /// <summary>
    /// The ID token has been validated (signature, issuer, audience, nonce). Map its (issuer, sub) to a user,
    /// and replace the provider's claims with this app's own session principal.
    /// </summary>
    private static async Task OnTokenValidatedAsync(TokenValidatedContext context)
    {
        var token = context.SecurityToken;
        var subject = token?.Subject;
        var issuer = token?.Issuer;
        if (string.IsNullOrEmpty(subject) || string.IsNullOrEmpty(issuer))
        {
            context.Fail("The identity token had no issuer or subject.");
            return;
        }

        var identity = new OidcIdentity(issuer, subject,
            PreferredUsername: context.Principal?.FindFirstValue("preferred_username"),
            Name: context.Principal?.FindFirstValue("name"));

        var accounts = context.HttpContext.RequestServices.GetRequiredService<OidcAccountService>();
        var result = await accounts.ResolveAsync(identity, context.HttpContext.RequestAborted);
        if (result.User is null)
        {
            context.Fail(new OidcRefusedException(result.Refusal ?? OidcRefusal.NoAccount));
            return;
        }

        context.Principal = AuthPrincipal.Create(result.User);
        context.Properties ??= new AuthenticationProperties();
        context.Properties.IsPersistent = true;
    }

    /// <summary>Any failure at the callback sends the browser back to the sign-in page with a short error code.</summary>
    private static Task OnRemoteFailure(RemoteFailureContext context)
    {
        var refused = context.Failure as OidcRefusedException ?? context.Failure?.InnerException as OidcRefusedException;
        var code = refused is null ? ErrorFailed : ErrorCodeFor(refused.Refusal);
        if (code == ErrorFailed)
        {
            var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(OidcSetup));
            // The exception type only: provider error messages can echo request values.
            logger.LogWarning("Single sign-on failed at the callback ({FailureType}).", context.Failure?.GetType().Name);
        }
        context.Response.Redirect("/login?error=" + code);
        context.HandleResponse();
        return Task.CompletedTask;
    }

    /// <summary>Registers the OIDC scheme only when OIDC is configured. Runs when the scheme list is first needed, after configuration is final.</summary>
    public static void AddSchemeWhenEnabled(AuthenticationOptions options, IOptions<AuthSettings> settings)
    {
        if (!settings.Value.OidcEnabled) return;
        options.AddScheme(AuthNames.OidcScheme, scheme =>
        {
            scheme.HandlerType = typeof(OpenIdConnectHandler);
            scheme.DisplayName = settings.Value.OidcLabel;
        });
    }
}

/// <summary>Raised inside the OIDC handler when a validated identity may not sign in. Carries no identity data.</summary>
public sealed class OidcRefusedException(OidcRefusal refusal)
    : Exception(refusal switch
    {
        OidcRefusal.Disabled => "This account has been disabled.",
        OidcRefusal.SetupRequired => "The first account must be created through set-up before single sign-on can be used.",
        _ => "There is no account here for this sign-in, and new accounts are not created automatically.",
    })
{
    public OidcRefusal Refusal { get; } = refusal;
}
