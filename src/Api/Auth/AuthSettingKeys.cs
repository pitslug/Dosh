namespace Budgeting.Api.Auth;

/// <summary>
/// Keys of the <c>Setting</c> rows that hold sign-in settings made in the app. A missing row means
/// "not set here": the environment, then the default, applies.
/// </summary>
public static class AuthSettingKeys
{
    public const string PasswordEnabled = "auth.password_enabled";
    public const string OidcIssuer = "auth.oidc.issuer";
    public const string OidcClientId = "auth.oidc.client_id";

    /// <summary>Encrypted with the data-protection purpose <see cref="SignInSettingsService.SecretPurpose"/>; never stored in clear.</summary>
    public const string OidcClientSecret = "auth.oidc.client_secret";

    /// <summary>The issuer the stored client secret was saved for. The secret is used only while the effective issuer still equals it.</summary>
    public const string OidcClientSecretIssuer = "auth.oidc.client_secret_issuer";

    public const string OidcScopes = "auth.oidc.scopes";
    public const string OidcLabel = "auth.oidc.label";
    public const string OidcAutoCreate = "auth.oidc.auto_create";

    /// <summary>Bumped on every saved change; carried in the sign-in state so a callback started under older settings is refused.</summary>
    public const string SettingsVersion = "auth.settings_version";

    /// <summary>SHA-256 of the last recovery file applied, so the same file is applied only once.</summary>
    public const string RecoveryFileHash = "auth.recovery_file_hash";

    /// <summary>The keys <see cref="SignInSettingsService"/> reads. An array so EF can turn <c>Contains</c> into SQL.</summary>
    public static readonly string[] All =
        [PasswordEnabled, OidcIssuer, OidcClientId, OidcClientSecret, OidcClientSecretIssuer, OidcScopes, OidcLabel, OidcAutoCreate, SettingsVersion];
}
