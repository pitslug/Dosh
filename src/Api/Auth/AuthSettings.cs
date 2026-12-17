namespace Budgeting.Api.Auth;

/// <summary>
/// The sign-in settings found in configuration (the container's environment or a secret file), bound lazily
/// through <c>IOptions&lt;AuthSettings&gt;</c> so values supplied by the test host are seen.
/// <para>
/// The <c>Env*</c> members are only the environment layer of settings that an admin can also set in the app.
/// Nothing reads them except <see cref="SignInSettingsService"/>, which merges them with the database; everything
/// else uses its <see cref="SignInSnapshot"/>. They are internal so other features cannot bypass the merge.
/// </para>
/// A class rather than a record on purpose: a record's generated <c>ToString</c> would print the client secret.
/// </summary>
public sealed class AuthSettings
{
    public const string DefaultAppName = "Dosh";
    public const string DefaultDataDir = "/config";

    /// <summary>Loopback, the private IPv4 ranges and the IPv6 unique local range.</summary>
    public const string DefaultTrustedProxies = "127.0.0.0/8,::1/128,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,fc00::/7";

    public const string RecoveryFileKey = "AUTH_RESET_ADMIN_PASSWORD_FILE";

    /// <summary>Where recovery writes its outcome as one word (docs/SPEC.md 4.34 "Reset password"); set by the Windows app.</summary>
    public const string RecoveryOutcomeFileKey = "AUTH_RESET_OUTCOME_FILE";

    // Settings that only ever come from the environment.
    public string AppName { get; set; } = DefaultAppName;
    public string TrustedProxies { get; set; } = DefaultTrustedProxies;

    /// <summary>True when <c>TRUSTED_PROXIES</c> was set, false when the default is in use (a warning at start-up).</summary>
    public bool TrustedProxiesFromSetting { get; set; }
    public string DataDir { get; set; } = DefaultDataDir;
    public string? RecoveryFile { get; set; }
    public string? RecoveryOutcomeFile { get; set; }

    // The environment layer of settings an admin can also change in the app. Null means "not set in the environment".
    internal bool? EnvPasswordEnabled { get; set; }
    internal string? EnvOidcIssuer { get; set; }
    internal string? EnvOidcClientId { get; set; }
    internal string? EnvOidcClientSecret { get; set; }
    internal string? EnvOidcScopes { get; set; }
    internal string? EnvOidcLabel { get; set; }
    internal bool? EnvOidcAutoCreate { get; set; }

    public void Load(IConfiguration config)
    {
        AppName = NonEmpty(config["APP_NAME"]) ?? DefaultAppName;
        var proxies = NonEmpty(config["TRUSTED_PROXIES"]);
        TrustedProxies = proxies ?? DefaultTrustedProxies;
        TrustedProxiesFromSetting = proxies is not null;
        DataDir = NonEmpty(config["DATA_DIR"]) ?? DefaultDataDir;
        RecoveryFile = NonEmpty(config[RecoveryFileKey]);
        RecoveryOutcomeFile = NonEmpty(config[RecoveryOutcomeFileKey]);

        // A value that is present but not a clear yes or no keeps the safe default and still counts as set,
        // so the app shows it as fixed by the server rather than silently letting the database decide.
        EnvPasswordEnabled = NonEmpty(config["AUTH_PASSWORD_ENABLED"]) is { } password ? ParseBool(password) ?? true : null;
        EnvOidcIssuer = NonEmpty(config["OIDC_ISSUER"]);
        EnvOidcClientId = NonEmpty(config["OIDC_CLIENT_ID"]);
        EnvOidcClientSecret = NonEmpty(config["OIDC_CLIENT_SECRET"]);
        EnvOidcScopes = NonEmpty(config["OIDC_SCOPES"]);
        EnvOidcLabel = NonEmpty(config["OIDC_LABEL"]);
        EnvOidcAutoCreate = NonEmpty(config["OIDC_AUTO_CREATE"]) is { } auto ? ParseBool(auto) ?? false : null;
    }

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static bool? ParseBool(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "true" or "1" or "yes" or "on" => true,
        "false" or "0" or "no" or "off" => false,
        _ => null,
    };
}
