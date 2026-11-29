namespace Budgeting.Api.Auth;

/// <summary>
/// The sign-in settings from configuration (docs/SPEC.md section 6). Bound lazily through
/// <c>IOptions&lt;AuthSettings&gt;</c>, so values supplied by the test host or a secret file are seen.
/// A class rather than a record on purpose: a record's generated <c>ToString</c> would print the client secret.
/// </summary>
public sealed class AuthSettings
{
    public const string DefaultAppName = "Dosh";
    public const string DefaultOidcLabel = "Single sign-on";
    public const string DefaultOidcScopes = "openid profile email";
    public const string DefaultDataDir = "/config";

    /// <summary>Loopback and the private IPv4 ranges.</summary>
    public const string DefaultTrustedProxies = "127.0.0.0/8,::1/128,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16";

    public string AppName { get; set; } = DefaultAppName;
    public bool PasswordEnabled { get; set; } = true;
    public string? OidcIssuer { get; set; }
    public string? OidcClientId { get; set; }
    public string? OidcClientSecret { get; set; }
    public string OidcScopes { get; set; } = DefaultOidcScopes;
    public string OidcLabel { get; set; } = DefaultOidcLabel;
    public bool OidcAutoCreate { get; set; }
    public string TrustedProxies { get; set; } = DefaultTrustedProxies;
    public string DataDir { get; set; } = DefaultDataDir;

    /// <summary>OIDC is on only when both the issuer and the client id are set.</summary>
    public bool OidcEnabled => !string.IsNullOrWhiteSpace(OidcIssuer) && !string.IsNullOrWhiteSpace(OidcClientId);

    public void Load(IConfiguration config)
    {
        AppName = NonEmpty(config["APP_NAME"]) ?? DefaultAppName;
        PasswordEnabled = ParseBool(config["AUTH_PASSWORD_ENABLED"], defaultValue: true);
        OidcIssuer = NonEmpty(config["OIDC_ISSUER"]);
        OidcClientId = NonEmpty(config["OIDC_CLIENT_ID"]);
        OidcClientSecret = NonEmpty(config["OIDC_CLIENT_SECRET"]);
        OidcScopes = NonEmpty(config["OIDC_SCOPES"]) ?? DefaultOidcScopes;
        OidcLabel = NonEmpty(config["OIDC_LABEL"]) ?? DefaultOidcLabel;
        // Anything other than a clear "yes" leaves auto-create off: it is the safe default.
        OidcAutoCreate = ParseBool(config["OIDC_AUTO_CREATE"], defaultValue: false);
        TrustedProxies = NonEmpty(config["TRUSTED_PROXIES"]) ?? DefaultTrustedProxies;
        DataDir = NonEmpty(config["DATA_DIR"]) ?? DefaultDataDir;
    }

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool ParseBool(string? value, bool defaultValue) => value?.Trim().ToLowerInvariant() switch
    {
        "true" or "1" or "yes" or "on" => true,
        "false" or "0" or "no" or "off" => false,
        _ => defaultValue,
    };
}
