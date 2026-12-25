using System.Globalization;
using System.Security.Claims;
using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Budgeting.Api.PhoneWeb;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Budgeting.Api.Auth;

/// <summary>
/// Generic OpenID Connect: authorisation code flow with PKCE against the configured issuer, using only standard
/// protocol behaviour and standard claims. No identity provider is named or special-cased here.
/// The options are built from the current <see cref="SignInSnapshot"/> each time <see cref="OidcSchemeManager"/>
/// drops the cached copy, so a change saved in the app applies without a restart.
/// </summary>
public static class OidcSetup
{
    /// <summary>
    /// Codes passed back to the web client as <c>?error=...</c>: to <c>/login</c> (or the phone
    /// version, <see cref="FailureTarget"/>) after a sign-in, or to the page that started a link or re-authentication. Never free text, so a crafted link cannot put words on the page.
    /// </summary>
    public const string ErrorNoAccount = "oidc_no_account";
    public const string ErrorDisabled = "oidc_disabled";
    public const string ErrorFailed = "oidc_failed";
    public const string ErrorSetupRequired = "oidc_setup_required";
    public const string ErrorSettingsChanged = "oidc_settings_changed";
    public const string ErrorLinkInUse = "oidc_link_in_use";
    public const string ErrorSessionMismatch = "oidc_session_mismatch";
    public const string ErrorReauthMismatch = "oidc_reauth_mismatch";
    public const string ErrorReauthNotFresh = "oidc_reauth_not_fresh";
    public const string ErrorNeedsHttps = "oidc_needs_https";
    public const string ErrorInviteInvalid = "invite_invalid";

    /// <summary>The words for <see cref="ErrorNeedsHttps"/>, everywhere they are shown (docs/SPEC.md 4.1d).</summary>
    public const string NeedsHttpsDetail =
        "Single sign-on needs HTTPS. Open this site at its https address; if it is behind a reverse proxy, add the proxy to TRUSTED_PROXIES.";

    /// <summary>
    /// True when a round trip must not start: the request is plain HTTP (after forwarded headers) and its host is neither
    /// <c>localhost</c> nor a loopback address. The host comes from the client; this is a message, not a guard, since a
    /// forged host only starts a round trip whose return address the provider refuses.
    /// </summary>
    public static bool NeedsHttps(HttpRequest request)
    {
        if (request.IsHttps) return false;
        var host = request.Host.Host.Trim('[', ']');
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) return false;
        return !(System.Net.IPAddress.TryParse(host, out var address) && System.Net.IPAddress.IsLoopback(address));
    }

    /// <summary>The 409 a JSON start answers over plain HTTP. The web client shows its detail.</summary>
    public static IResult NeedsHttpsProblem() =>
        Results.Problem(title: "Single sign-on needs HTTPS", detail: NeedsHttpsDetail, statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["code"] = ErrorNeedsHttps });
    public const string ErrorInviteUsernameTaken = "invite_username_taken";

    public static string ErrorCodeFor(OidcRefusal refusal) => refusal switch
    {
        OidcRefusal.InviteInvalid => ErrorInviteInvalid,
        OidcRefusal.InviteUsernameTaken => ErrorInviteUsernameTaken,
        OidcRefusal.NoAccount => ErrorNoAccount,
        OidcRefusal.Disabled => ErrorDisabled,
        OidcRefusal.SetupRequired => ErrorSetupRequired,
        OidcRefusal.SettingsChanged => ErrorSettingsChanged,
        OidcRefusal.LinkInUse => ErrorLinkInUse,
        OidcRefusal.SessionMismatch => ErrorSessionMismatch,
        OidcRefusal.ReauthMismatch => ErrorReauthMismatch,
        OidcRefusal.ReauthNotFresh => ErrorReauthNotFresh,
        _ => ErrorFailed,
    };

    /// <summary>
    /// Where a refused or failed round trip sends the browser. A sign-in begun in the phone version on the web goes back to it
    /// (docs/SPEC.md 4.44), because the website's sign-in page is outside a phone's home-screen app.
    /// </summary>
    public static string FailureTarget(OidcFlowMode mode, string? returnUrl, string code) => mode switch
    {
        OidcFlowMode.SignIn => (returnUrl == PhoneWebFeature.Start ? PhoneWebFeature.Start : "/login") + "?error=" + code,
        OidcFlowMode.Join => OidcFlow.JoinPath + "?error=" + code,
        OidcFlowMode.App => AppAddress.SignedIn + "?error=" + code,
        _ => OidcFlow.ReturnWithError(returnUrl, code),
    };

    /// <summary>The most the handler reads from the provider in one response. The issuer test call has its own, smaller cap.</summary>
    public const int BackchannelMaxBytes = 256 * 1024;

    public static readonly TimeSpan BackchannelTimeout = TimeSpan.FromSeconds(10);

    public static void Configure(OpenIdConnectOptions options, SignInSnapshot settings, OidcHttpHandlerFactory handlers)
    {
        options.Authority = settings.Issuer.Value;
        options.ClientId = settings.ClientId.Value;
        options.ClientSecret = settings.ClientSecret;
        options.ResponseType = OpenIdConnectResponseType.Code;
        // The provider sends the browser back with a GET. A form post from the provider's site would not carry
        // the SameSite=Lax session cookie, which linking and re-authentication need to see.
        options.ResponseMode = OpenIdConnectResponseMode.Query;
        options.UsePkce = true;
        // The browser carries the request, as it always has. Left alone, .NET 9 and later send it from here first (with the
        // client secret) to any provider that offers it.
        options.PushedAuthorizationBehavior = PushedAuthorizationBehavior.Disable;
        options.CallbackPath = AuthNames.OidcCallbackPath;
        // Left at its default the handler would answer /signout-oidc by ending the session of whoever's browser a page anywhere
        // sends there. Nothing here uses it, so it is an unknown address like any other.
        options.RemoteSignOutPath = PathString.Empty;
        options.SignInScheme = AuthNames.CookieScheme;
        options.SaveTokens = false;                       // tokens are not kept in the session
        options.MapInboundClaims = false;                 // keep the standard claim names ("sub", "name", ...)
        options.GetClaimsFromUserInfoEndpoint = false;
        options.RequireHttpsMetadata = !OutboundHttp.IsLoopbackHttp(settings.Issuer.Value);
        // The back channel (discovery, key set, token endpoint) is built here, so the framework does not build its own
        // with a 10 MB cap: a larger response than BackchannelMaxBytes fails the fetch (docs/SPEC.md 4.1d).
        options.Backchannel = new HttpClient(handlers.Create(), disposeHandler: false)
        {
            Timeout = BackchannelTimeout,
            MaxResponseContentBufferSize = BackchannelMaxBytes,
        };
        options.BackchannelTimeout = BackchannelTimeout;

        options.Scope.Clear();
        foreach (var scope in settings.Scopes.Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            options.Scope.Add(scope);
        if (!options.Scope.Contains(OpenIdConnectScope.OpenId)) options.Scope.Add(OpenIdConnectScope.OpenId);

        options.Events.OnMessageReceived = OnMessageReceived;
        options.Events.OnTokenValidated = OnTokenValidatedAsync;
        options.Events.OnTicketReceived = OnTicketReceived;
        options.Events.OnRemoteFailure = OnRemoteFailure;
    }

    private const string FlowItem = "auth.oidc.flow";

    private sealed record FlowInfo(OidcFlowMode Mode, string? ReturnUrl);

    /// <summary>
    /// The provider has sent the browser back and the state has been decrypted. Remember the flow for the failure
    /// page, and refuse a round trip that began under settings which have changed since.
    /// </summary>
    private static Task OnMessageReceived(MessageReceivedContext context)
    {
        if (context.Properties is null) return Task.CompletedTask; // no readable state: the handler refuses it itself
        var mode = OidcFlow.ModeOf(context.Properties);
        context.HttpContext.Items[FlowItem] = new FlowInfo(mode, context.Properties.RedirectUri);

        var settings = context.HttpContext.RequestServices.GetRequiredService<SignInSettingsService>().Current;
        if (!OidcFlow.IsCurrentVersion(context.Properties, settings.Version))
            Refuse(context, mode, context.Properties.RedirectUri, OidcRefusal.SettingsChanged);
        return Task.CompletedTask;
    }

    /// <summary>
    /// The ID token's signature, issuer, audience and lifetime have been checked. The rest (its nonce, who it was issued to, the
    /// access token it goes with) the framework checks after this event, when everything below has been saved, so the first
    /// step here is that same check. It runs again afterwards: a success here never calls <c>HandleResponse</c>. Hand the
    /// identity to the service for this kind of round trip, and replace the provider's claims with this app's own session principal.
    /// </summary>
    private static async Task OnTokenValidatedAsync(TokenValidatedContext context)
    {
        var services = context.HttpContext.RequestServices;
        var settings = services.GetRequiredService<SignInSettingsService>().Current;
        var mode = OidcFlow.ModeOf(context.Properties);
        var returnUrl = context.Properties?.RedirectUri;
        var ct = context.HttpContext.RequestAborted;

        if (!PassesTheFrameworksLateCheck(context))
        {
            Refuse(context, mode, returnUrl, OidcRefusal.Failed);
            return;
        }

        // Joining creates a new account and signs it in, so it must never replace a session this browser already has.
        // Checked before anything else about the identity; a valid session is left exactly as it was.
        if (mode == OidcFlowMode.Join && (await context.HttpContext.AuthenticateAsync(AuthNames.CookieScheme)).Succeeded)
        {
            Refuse(context, mode, returnUrl, OidcRefusal.SessionMismatch);
            return;
        }

        // A save may have committed a new version that this snapshot does not have yet (its reload not run, or failed).
        // The stored version must equal both the round trip's and the snapshot's; a stale snapshot is reloaded.
        var stored = await StoredSettingsVersionAsync(services.GetRequiredService<AppDbContext>(), ct);
        if (!OidcFlow.IsCurrentVersion(context.Properties, stored) || stored != settings.Version)
        {
            Refuse(context, mode, returnUrl, OidcRefusal.SettingsChanged);
            if (stored != settings.Version) ReloadSettings(services);
            return;
        }

        // The check above only narrows the window: the save this callback makes is also conditional on the version just
        // read, so a settings save that commits after the check refuses the round trip rather than letting it complete.
        services.GetRequiredService<SettingsVersionHold>().Expect(stored);

        var token = context.SecurityToken;
        if (string.IsNullOrEmpty(token?.Subject) || !string.Equals(token.Issuer, settings.Issuer.Value, StringComparison.Ordinal))
        {
            Refuse(context, mode, returnUrl, OidcRefusal.Failed);
            return;
        }

        // The phone app is let in only on a sign-in the person has just made. A provider that sends no time is let through,
        // since not all do; a time that cannot be read is not the same as none.
        if (mode == OidcFlowMode.App && token.Payload.ContainsKey("auth_time")
            && (AuthTime(token) is not { } signedInAt || services.GetRequiredService<TimeProvider>().GetUtcNow() - signedInAt > OidcReauthService.MaxAge))
        {
            Refuse(context, mode, returnUrl, OidcRefusal.ReauthNotFresh);
            return;
        }

        var identity = new OidcIdentity(token.Issuer, token.Subject,
            PreferredUsername: context.Principal?.FindFirstValue("preferred_username"),
            Name: context.Principal?.FindFirstValue("name"));

        ClaimsPrincipal? principal;
        try
        {
            principal = await ResolvePrincipalAsync(context, services, mode, returnUrl, identity, token, ct);
        }
        catch (SettingsChangedDuringCallbackException)
        {
            Refuse(context, mode, returnUrl, OidcRefusal.SettingsChanged);
            ReloadSettings(services);
            return;
        }
        if (principal is null) return; // refused already

        context.Principal = principal;
        context.Properties ??= new AuthenticationProperties();
        context.Properties.IsPersistent = true;
    }

    /// <summary>
    /// The handler's own call after this event, with what it passes: the check keeps no state, so running it twice changes nothing.
    /// <see cref="TokenValidatedContext.Nonce"/> is empty unless the token's nonce is one of this browser's own nonce cookies.
    /// </summary>
    private static bool PassesTheFrameworksLateCheck(TokenValidatedContext context)
    {
        try
        {
            context.Options.ProtocolValidator.ValidateTokenResponse(new OpenIdConnectProtocolValidationContext
            {
                ClientId = context.Options.ClientId,
                ProtocolMessage = context.TokenEndpointResponse,
                ValidatedIdToken = context.SecurityToken,
                Nonce = context.Nonce,
            });
            return true;
        }
        catch (OpenIdConnectProtocolException)
        {
            return false;
        }
    }

    /// <summary>
    /// Hands the identity to the service for this kind of round trip and returns this app's own session principal, or
    /// null once the round trip has been refused. Every save made here is held to the settings version the callback read.
    /// </summary>
    private static async Task<ClaimsPrincipal?> ResolvePrincipalAsync(TokenValidatedContext context, IServiceProvider services, OidcFlowMode mode,
        string? returnUrl, OidcIdentity identity, System.IdentityModel.Tokens.Jwt.JwtSecurityToken token, CancellationToken ct)
    {
        ClaimsPrincipal principal;
        switch (mode)
        {
            case OidcFlowMode.Link:
            {
                // Linking re-issues the browser's current session: the same session id, no new row. The ids of the
                // person's other rows are read before the link's stamp save and removed after it.
                var cookie = (await context.HttpContext.AuthenticateAsync(AuthNames.CookieScheme)).Principal;
                var current = OidcFlow.FromPrincipal(cookie);
                var sessionId = AuthPrincipal.SessionId(cookie);
                if (current is null || sessionId is null) { Refuse(context, mode, returnUrl, OidcRefusal.SessionMismatch); return null; }
                var others = await SessionStore.IdsOfAsync(services.GetRequiredService<AppDbContext>(), current.UserId, sessionId, ct);
                var result = await services.GetRequiredService<OidcLinkService>()
                    .LinkAsync(new OidcLinkAttempt(OidcFlow.StartedBy(context.Properties), current, identity), ct);
                if (result.User is null) { Refuse(context, mode, returnUrl, result.Refusal!.Value); return null; }
                principal = AuthPrincipal.Create(result.User, sessionId);
                await services.GetRequiredService<SessionStore>().RemoveAsync(others);
                break;
            }
            case OidcFlowMode.Reauth:
            {
                var cookie = (await context.HttpContext.AuthenticateAsync(AuthNames.CookieScheme)).Principal;
                var current = OidcFlow.FromPrincipal(cookie);
                var sessionId = AuthPrincipal.SessionId(cookie);
                if (current is null || sessionId is null) { Refuse(context, mode, returnUrl, OidcRefusal.SessionMismatch); return null; }
                var result = await services.GetRequiredService<OidcReauthService>()
                    .ConfirmAsync(new OidcReauthAttempt(OidcFlow.StartedBy(context.Properties), current, identity, AuthTime(token)), ct);
                if (result.User is null) { Refuse(context, mode, returnUrl, result.Refusal!.Value); return null; }
                // Re-authentication writes nothing of its own, so it makes a held save of the version row alone: a
                // settings save that committed after the check refuses it, as it refuses every other mode.
                await services.GetRequiredService<SettingsVersionHold>().SaveAsync(services.GetRequiredService<AppDbContext>(), ct);
                principal = AuthPrincipal.Create(result.User, sessionId, result.ReauthAt);
                break;
            }
            case OidcFlowMode.Join:
            {
                var join = OidcFlow.JoinOf(context.Properties);
                if (join is null) { Refuse(context, mode, returnUrl, OidcRefusal.Failed); return null; }
                var result = await services.GetRequiredService<InviteService>()
                    .CreateAccountAsync(join.InviteId, join.TokenHash, join.Username, join.DisplayName, passwordHash: null, identity, ct);
                if (result.User is null)
                {
                    var refusal = result.Outcome switch
                    {
                        InviteOutcome.LinkInUse => OidcRefusal.LinkInUse,
                        InviteOutcome.UsernameTaken => OidcRefusal.InviteUsernameTaken,
                        _ => OidcRefusal.InviteInvalid,
                    };
                    Refuse(context, mode, returnUrl, refusal);
                    return null;
                }
                principal = AuthPrincipal.Create(result.User, result.SessionId);
                break;
            }
            default:
            {
                var result = await services.GetRequiredService<OidcAccountService>().ResolveAsync(identity, ct);
                if (result.User is null) { Refuse(context, mode, returnUrl, result.Refusal ?? OidcRefusal.NoAccount); return null; }
                principal = AuthPrincipal.Create(result.User, result.SessionId);
                break;
            }
        }
        return principal;
    }

    /// <summary>
    /// Every check on the answer has passed, the nonce included, and nobody has been signed in yet. For the phone app alone
    /// (docs/SPEC.md 4.41), the browser gets no session cookie: the code for the session already started is made here (and
    /// only here) and held for the server's own confirm page (<see cref="AppSignInConfirm"/>), whose Continue sends the browser
    /// on to the app's own address with it. Every other round trip goes on as it was.
    /// </summary>
    private static Task OnTicketReceived(TicketReceivedContext context)
    {
        var mode = OidcFlow.ModeOf(context.Properties);
        var principal = context.Principal;
        if (mode != OidcFlowMode.App)
        {
            if (mode is OidcFlowMode.SignIn or OidcFlowMode.Join && OidcFlow.FromPrincipal(principal) is { } signedIn)
                AppEvents.SingleSignOnSucceeded(AppEvents.Logger(context.HttpContext, AppEvents.SignInCategory), signedIn.UserId, ClientAddress.Of(context.HttpContext));
            return Task.CompletedTask;
        }

        if (OidcFlow.ChallengeOf(context.Properties) is not { } challenge
            || OidcFlow.FromPrincipal(principal) is not { } user || AuthPrincipal.SessionId(principal) is not { } sessionId)
        {
            context.Response.Redirect(FailureTarget(OidcFlowMode.App, null, ErrorFailed));
        }
        else
        {
            var code = context.HttpContext.RequestServices.GetRequiredService<AppSignInCodes>()
                .Make(new AppSignIn(challenge, user.UserId, sessionId, user.Stamp));
            AppSignInConfirm.SendToPage(context.HttpContext, code, user.UserId, sessionId);
        }
        context.HandleResponse();
        return Task.CompletedTask;
    }

    /// <summary>The settings version as stored, read with no tracking. The row always exists; were it missing this reads 0, and the held save that follows refuses the round trip.</summary>
    private static async Task<int> StoredSettingsVersionAsync(AppDbContext db, CancellationToken ct)
    {
        var value = await db.Set<Setting>().AsNoTracking().Where(s => s.Key == AuthSettingKeys.SettingsVersion).Select(s => s.Value).SingleOrDefaultAsync(ct);
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : 0;
    }

    /// <summary>Swaps in the settings in force and re-applies the scheme, as a save does. A failure is logged by type; the refusal stands.</summary>
    internal static void ReloadSettings(IServiceProvider services)
    {
        try
        {
            services.GetRequiredService<OidcSchemeManager>().ReloadAndApply(services.GetRequiredService<SignInSettingsService>());
        }
        catch (Exception ex)
        {
            AppEvents.SettingsReloadFailed(services.GetRequiredService<ILoggerFactory>().CreateLogger(AppEvents.SignInCategory), ex.GetType().Name);
        }
    }

    /// <summary>The validated token's <c>auth_time</c> (when the person last actually signed in at the provider), if it has one.</summary>
    private static DateTimeOffset? AuthTime(System.IdentityModel.Tokens.Jwt.JwtSecurityToken token) =>
        token.Payload.TryGetValue("auth_time", out var value)
        && long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    /// <summary>Ends the round trip with a redirect carrying a fixed code. Nothing about the identity is logged.</summary>
    private static void Refuse(RemoteAuthenticationContext<OpenIdConnectOptions> context, OidcFlowMode mode, string? returnUrl, OidcRefusal refusal)
    {
        var code = ErrorCodeFor(refusal);
        context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(OidcSetup))
            .LogWarning("A single sign-on round trip ({Mode}) was refused: {Code}.", mode, code);
        context.Response.Redirect(FailureTarget(mode, returnUrl, code));
        context.HandleResponse();
    }

    /// <summary>Any other failure at the callback (a provider error, a token that fails validation) gets the generic code.</summary>
    private static Task OnRemoteFailure(RemoteFailureContext context)
    {
        var (mode, returnUrl) = context.HttpContext.Items[FlowItem] as FlowInfo ?? new FlowInfo(OidcFlowMode.SignIn, null);
        // The exception type only: provider error messages can echo request values.
        context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(OidcSetup))
            .LogWarning("Single sign-on failed at the callback ({FailureType}).", context.Failure?.GetType().Name);
        context.Response.Redirect(FailureTarget(mode, returnUrl, ErrorFailed));
        context.HandleResponse();
        return Task.CompletedTask;
    }

    /// <summary>Registers the OIDC scheme at start-up when it is configured. Later changes go through <see cref="OidcSchemeManager"/>.</summary>
    public static void AddSchemeWhenEnabled(AuthenticationOptions options, SignInSettingsService settings)
    {
        var current = settings.Current;
        if (!current.OidcEnabled) return;
        options.AddScheme(AuthNames.OidcScheme, scheme =>
        {
            scheme.HandlerType = typeof(OpenIdConnectHandler);
            scheme.DisplayName = current.Label.Value;
        });
    }
}
