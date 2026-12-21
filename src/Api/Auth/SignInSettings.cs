using System.Globalization;
using System.Security.Cryptography;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Auth;

/// <summary>One effective setting and whether the environment fixed it (and so the app cannot change it).</summary>
public readonly record struct SettingValue<T>(T Value, bool FromEnvironment);

/// <summary>
/// The effective sign-in settings at one moment: environment first, then the database, then the default.
/// Immutable; <see cref="SignInSettingsService"/> swaps in a new one after every change.
/// A class rather than a record so the client secret can never be printed by a generated <c>ToString</c>.
/// </summary>
public sealed class SignInSnapshot
{
    public const string DefaultScopes = "openid profile email";
    public const string DefaultLabel = "Single sign-on";

    public required SettingValue<bool> PasswordEnabled { get; init; }
    public required SettingValue<string?> Issuer { get; init; }
    public required SettingValue<string?> ClientId { get; init; }
    public required SettingValue<string> Scopes { get; init; }
    public required SettingValue<string> Label { get; init; }
    public required SettingValue<bool> AutoCreate { get; init; }

    /// <summary>The decrypted client secret, or null. Only the OIDC handler reads it; it is never returned or logged.</summary>
    public required string? ClientSecret { get; init; }

    public required bool SecretFromEnvironment { get; init; }

    /// <summary>A secret is stored in the database but could not be decrypted (the keys were lost): it must be entered again.</summary>
    public required bool SecretUnreadable { get; init; }

    public required int Version { get; init; }

    /// <summary>Single sign-on is on when both the issuer and the client id are set.</summary>
    public bool OidcEnabled => !string.IsNullOrWhiteSpace(Issuer.Value) && !string.IsNullOrWhiteSpace(ClientId.Value);

    public bool SecretSet => ClientSecret is not null;

    /// <summary>True when the user has a single-sign-on link that matches the current issuer. A link under any other issuer counts for nothing.</summary>
    public bool HasCurrentLink(User user) =>
        user.OidcSubject is not null && Issuer.Value is not null && string.Equals(user.OidcIssuer, Issuer.Value, StringComparison.Ordinal);
}

/// <summary>
/// The one place sign-in settings are read from. Merges the environment (<see cref="AuthSettings"/>) with the
/// <c>Setting</c> rows and caches the result; <see cref="Reload"/> is called after every change.
/// </summary>
public sealed class SignInSettingsService(
    IOptions<AuthSettings> environment,
    IServiceScopeFactory scopes,
    IDataProtectionProvider dataProtection,
    ILogger<SignInSettingsService> logger)
{
    /// <summary>The data-protection purpose used only for the client secret.</summary>
    public const string SecretPurpose = "Budgeting.Auth.OidcClientSecret.v1";

    private readonly object _lock = new();
    private volatile SignInSnapshot? _current;
    private volatile bool _passwordForcedOn;

    public SignInSnapshot Current => _current ?? Reload();

    public IDataProtector SecretProtector => dataProtection.CreateProtector(SecretPurpose);

    /// <summary>The recovery file was applied at this start: password sign-in is on for this run whatever else says.</summary>
    public void ForcePasswordSignInForThisRun()
    {
        _passwordForcedOn = true;
        Reload();
    }

    /// <summary>
    /// Reads the settings rows and swaps in a new snapshot. A failed read throws: answering from the environment
    /// alone would silently undo what an admin saved (for example turn password sign-in back on), so it must
    /// never be used as a fallback. The database is ready before anything asks: Program.cs initialises it
    /// before the app starts, and the first read is made by <see cref="SignInStartup"/>.
    /// </summary>
    public SignInSnapshot Reload()
    {
        lock (_lock)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rows = db.Set<Setting>().AsNoTracking()
                .Where(s => AuthSettingKeys.All.Contains(s.Key))
                .ToDictionary(s => s.Key, s => s.Value);
            var snapshot = Build(rows);
            _current = snapshot;
            return snapshot;
        }
    }

    /// <summary>
    /// Whether password sign-in is on, from the environment's <c>AUTH_PASSWORD_ENABLED</c>, else the stored setting
    /// (<paramref name="storedRow"/>), else on. The one rule: the snapshot and recovery's outcome both read it.
    /// </summary>
    internal static bool PasswordSignInOn(AuthSettings env, string? storedRow) =>
        env.EnvPasswordEnabled ?? AuthSettings.ParseBool(string.IsNullOrWhiteSpace(storedRow) ? null : storedRow) ?? true;

    private SignInSnapshot Build(IReadOnlyDictionary<string, string> rows)
    {
        var env = environment.Value;
        string? Row(string key) => rows.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

        SettingValue<bool> Bool(bool? fromEnv, string key, bool fallback) =>
            fromEnv is { } e ? new(e, true) : new(AuthSettings.ParseBool(Row(key)) ?? fallback, false);
        SettingValue<string?> Text(string? fromEnv, string key) =>
            fromEnv is not null ? new(fromEnv, true) : new(Row(key), false);
        SettingValue<string> TextOr(string? fromEnv, string key, string fallback) =>
            fromEnv is not null ? new(fromEnv, true) : new(Row(key) ?? fallback, false);

        var password = _passwordForcedOn
            ? new SettingValue<bool>(true, true)
            : new SettingValue<bool>(PasswordSignInOn(env, Row(AuthSettingKeys.PasswordEnabled)), env.EnvPasswordEnabled is not null);

        var issuer = Text(env.EnvOidcIssuer, AuthSettingKeys.OidcIssuer);
        string? secret = env.EnvOidcClientSecret;
        var unreadable = false;
        var storedSecret = secret is null ? Row(AuthSettingKeys.OidcClientSecret) : null;
        if (storedSecret is not null && !string.Equals(rows.GetValueOrDefault(AuthSettingKeys.OidcClientSecretIssuer), issuer.Value ?? "", StringComparison.Ordinal))
        {
            // Saved for a different issuer (for example the environment now names another one): never send it.
            storedSecret = null;
            logger.LogWarning("The stored single sign-on client secret was saved for a different issuer, so it is not used. Enter it again in Settings.");
        }
        if (storedSecret is { } protectedSecret)
        {
            try
            {
                secret = SecretProtector.Unprotect(protectedSecret);
            }
            catch (CryptographicException)
            {
                unreadable = true;
                logger.LogWarning("The stored single sign-on client secret cannot be decrypted, probably because the signing keys were lost. Enter it again in Settings.");
            }
        }

        return new SignInSnapshot
        {
            PasswordEnabled = password,
            Issuer = issuer,
            ClientId = Text(env.EnvOidcClientId, AuthSettingKeys.OidcClientId),
            Scopes = TextOr(env.EnvOidcScopes, AuthSettingKeys.OidcScopes, SignInSnapshot.DefaultScopes),
            Label = TextOr(env.EnvOidcLabel, AuthSettingKeys.OidcLabel, SignInSnapshot.DefaultLabel),
            AutoCreate = Bool(env.EnvOidcAutoCreate, AuthSettingKeys.OidcAutoCreate, false),
            ClientSecret = secret,
            SecretFromEnvironment = env.EnvOidcClientSecret is not null,
            SecretUnreadable = unreadable,
            Version = int.TryParse(Row(AuthSettingKeys.SettingsVersion), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0,
        };
    }
}
