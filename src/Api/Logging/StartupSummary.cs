using System.Data.Common;
using Budgeting.Api.About;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Logging;

/// <summary>
/// A few information lines once the app has started (docs/SPEC.md 6.1): name and version, the install kind and whether the
/// release check is on (docs/SPEC.md 4.36), the database (provider, host,
/// port and name; never a user or password), migrations applied at this start and the snapshot taken before them
/// (docs/SPEC.md 6.2), the data directory, whether the sign-in keys are kept there and whether their files are
/// owner-only, which sign-in methods are on (single sign-on by its issuer's host only), the trusted proxies and where they came from, and the port. Warnings follow for an unset
/// <c>TRUSTED_PROXIES</c> and a stored client secret that cannot be read (docs/SPEC.md 4.1d).
/// Written when the host has started, so the sign-in settings are the ones in force.
/// </summary>
public static partial class StartupSummary
{
    public const string Category = "Budgeting.Api.Startup";

    /// <summary>The version the build was given, as the version read serves it (<see cref="AppVersion"/>).</summary>
    public static string Version => AppVersion.Current;

    /// <summary>What the start-up line says about the database. Built from the connection's parsed parts, never its string.</summary>
    public static IReadOnlyDictionary<string, object?> DescribeDatabase(DbConnection connection)
    {
        switch (connection)
        {
            case Npgsql.NpgsqlConnection pg:
                var parts = new Npgsql.NpgsqlConnectionStringBuilder(pg.ConnectionString);
                return new Dictionary<string, object?> { ["Provider"] = "postgres", ["Host"] = parts.Host, ["Port"] = parts.Port, ["Database"] = parts.Database };
            case Microsoft.Data.Sqlite.SqliteConnection sqlite:
                return new Dictionary<string, object?> { ["Provider"] = "sqlite", ["File"] = sqlite.DataSource };
            default:
                return new Dictionary<string, object?> { ["Provider"] = connection.GetType().Name };
        }
    }

    /// <summary>Writes the summary when the app has started.</summary>
    public static void WriteWhenStarted(WebApplication app, DatabaseReady database)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(Category);
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            try
            {
                Write(app.Services, logger, database);
            }
            catch (Exception ex)
            {
                CouldNotWrite(logger, ex.GetType().Name);
            }
        });
    }

    private static void Write(IServiceProvider services, ILogger logger, DatabaseReady database)
    {
        var environment = services.GetRequiredService<IOptions<AuthSettings>>().Value;
        var platform = services.GetService<HostPlatform>() ?? HostPlatform.Current;
        Started(logger, environment.AppName, Version);
        var install = services.GetRequiredService<InstallSettings>();
        Install(logger, install.KindWord, OnOff(install.ChecksForUpdates));

        var db = database.Description;
        if (db.TryGetValue("Host", out var host))
            PostgresReady(logger, (string?)db["Provider"], host?.ToString(), db["Port"] as int?, db["Database"]?.ToString(), database.MigrationsApplied, database.LatestMigration, database.Snapshot);
        else
            FileReady(logger, (string?)db["Provider"], db.GetValueOrDefault("File")?.ToString() is { } file ? PathForLog(file, platform) : null, database.MigrationsApplied, database.LatestMigration, database.Snapshot);

        var signIn = services.GetRequiredService<SignInSettingsService>().Current;
        var issuerHost = signIn.OidcEnabled && Uri.TryCreate(signIn.Issuer.Value, UriKind.Absolute, out var issuer) ? issuer.Host : null;
        SignInMethods(logger, OnOff(signIn.PasswordEnabled.Value), OnOff(signIn.OidcEnabled), issuerHost);
        if (signIn.SecretUnreadable) SecretUnreadable(logger);

        var keys = services.GetRequiredService<KeyStorageStatus>();
        DataDirectory(logger, PathForLog(environment.DataDir, platform), keys.KeysInDataDir ? "yes" : "no", services.GetRequiredService<KeyStorageState>().KeyFilesOwnerOnly);

        var forwarded = services.GetRequiredService<IOptions<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>>().Value;
        TrustedProxies(logger, ForwardedHeadersSetup.Describe(forwarded), environment.TrustedProxiesFromSetting ? "setting" : "default");
        if (!environment.TrustedProxiesFromSetting) TrustedProxiesUnset(logger);
        if (ForwardedHeadersSetup.TrustsEveryone(forwarded)) TrustedProxiesEveryone(logger);

        var addresses = services.GetService<IServer>()?.Features.Get<IServerAddressesFeature>()?.Addresses;
        var ports = addresses?.Select(a => Uri.TryCreate(a.Replace("*", "host", StringComparison.Ordinal).Replace("+", "host", StringComparison.Ordinal), UriKind.Absolute, out var u) ? u.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) : null)
            .OfType<string>().Distinct().ToList();
        if (ports is { Count: > 0 }) Listening(logger, string.Join(",", ports));
    }

    private static string OnOff(bool on) => on ? "on" : "off";

    /// <summary>
    /// A path as the start-up line writes it (docs/SPEC.md 4.34 "Logs"): on Windows, a path under <c>%LOCALAPPDATA%</c> is
    /// written relative to it, so a pasted log does not carry the Windows account's name; anything else is unchanged.
    /// </summary>
    public static string PathForLog(string path, HostPlatform platform)
    {
        const string Shown = "%LOCALAPPDATA%";
        if (!platform.IsWindows) return path;
        var root = platform.Variable("LOCALAPPDATA")?.Trim().TrimEnd('\\', '/');
        if (string.IsNullOrEmpty(root) || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return path;
        if (path.Length == root.Length) return Shown;
        return path[root.Length] is '\\' or '/' ? Shown + path[root.Length..] : path;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Started {App} {Version}")]
    private static partial void Started(ILogger logger, string app, string version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Install {InstallKind} {UpdateCheck}")]
    private static partial void Install(ILogger logger, string installKind, string updateCheck);

    [LoggerMessage(Level = LogLevel.Information, Message = "Database ready {Provider} {Host} {Port} {Database} {MigrationsApplied} {LatestMigration} {Snapshot}")]
    private static partial void PostgresReady(ILogger logger, string? provider, string? host, int? port, string? database, int migrationsApplied, string? latestMigration, string snapshot);

    [LoggerMessage(Level = LogLevel.Information, Message = "Database ready {Provider} {File} {MigrationsApplied} {LatestMigration} {Snapshot}")]
    private static partial void FileReady(ILogger logger, string? provider, string? file, int migrationsApplied, string? latestMigration, string snapshot);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sign-in methods {Password} {SingleSignOn} {IssuerHost}")]
    private static partial void SignInMethods(ILogger logger, string password, string singleSignOn, string? issuerHost);

    [LoggerMessage(Level = LogLevel.Information, Message = "Data directory {DataDir} {SignInKeysKept} {KeyFilesOwnerOnly}")]
    private static partial void DataDirectory(ILogger logger, string dataDir, string signInKeysKept, string keyFilesOwnerOnly);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The stored single sign-on client secret cannot be read and must be entered again in Settings.")]
    private static partial void SecretUnreadable(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Trusted proxies {Networks} {Source}")]
    private static partial void TrustedProxies(ILogger logger, string networks, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "TRUSTED_PROXIES is not set, so any private address is believed; set TRUSTED_PROXIES to your proxy's fixed address.")]
    private static partial void TrustedProxiesUnset(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "TRUSTED_PROXIES believes every address, so any visitor can claim to be at another one; set it to your proxy's fixed address.")]
    private static partial void TrustedProxiesEveryone(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Listening {Ports}")]
    private static partial void Listening(ILogger logger, string ports);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The start-up summary could not be written {FailureType}")]
    private static partial void CouldNotWrite(ILogger logger, string failureType);
}

/// <summary>
/// Whether the app runs on Windows and how it reads an environment variable, for the start-up line's paths. Tests register
/// their own; otherwise the process's.
/// </summary>
public sealed record HostPlatform(bool IsWindows, Func<string, string?> Variable)
{
    public static HostPlatform Current { get; } = new(OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable);
}
