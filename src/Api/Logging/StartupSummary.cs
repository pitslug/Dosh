using System.Data.Common;
using System.Reflection;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Logging;

/// <summary>
/// A few information lines once the app has started (docs/SPEC.md 6.1): name and version, the database (provider, host,
/// port and name; never a user or password), migrations applied at this start, the data directory and whether the
/// sign-in keys are kept there, which sign-in methods are on (single sign-on by its issuer's host only), and the port.
/// Written when the host has started, so the sign-in settings are the ones in force.
/// </summary>
public static partial class StartupSummary
{
    public const string Category = "Budgeting.Api.Startup";

    /// <summary>The assembly's informational version: the commit in a published image, "dev" otherwise.</summary>
    public static string Version =>
        typeof(StartupSummary).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion is { Length: > 0 } v ? v : "dev";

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
        Started(logger, environment.AppName, Version);

        var db = database.Description;
        if (db.TryGetValue("Host", out var host))
            PostgresReady(logger, (string?)db["Provider"], host?.ToString(), db["Port"] as int?, db["Database"]?.ToString(), database.MigrationsApplied, database.LatestMigration);
        else
            FileReady(logger, (string?)db["Provider"], db.GetValueOrDefault("File")?.ToString(), database.MigrationsApplied, database.LatestMigration);

        var signIn = services.GetRequiredService<SignInSettingsService>().Current;
        var issuerHost = signIn.OidcEnabled && Uri.TryCreate(signIn.Issuer.Value, UriKind.Absolute, out var issuer) ? issuer.Host : null;
        SignInMethods(logger, OnOff(signIn.PasswordEnabled.Value), OnOff(signIn.OidcEnabled), issuerHost);

        DataDirectory(logger, environment.DataDir, services.GetRequiredService<KeyStorageStatus>().KeysInDataDir ? "yes" : "no");

        var addresses = services.GetService<IServer>()?.Features.Get<IServerAddressesFeature>()?.Addresses;
        var ports = addresses?.Select(a => Uri.TryCreate(a.Replace("*", "host", StringComparison.Ordinal).Replace("+", "host", StringComparison.Ordinal), UriKind.Absolute, out var u) ? u.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) : null)
            .OfType<string>().Distinct().ToList();
        if (ports is { Count: > 0 }) Listening(logger, string.Join(",", ports));
    }

    private static string OnOff(bool on) => on ? "on" : "off";

    [LoggerMessage(Level = LogLevel.Information, Message = "Started {App} {Version}")]
    private static partial void Started(ILogger logger, string app, string version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Database ready {Provider} {Host} {Port} {Database} {MigrationsApplied} {LatestMigration}")]
    private static partial void PostgresReady(ILogger logger, string? provider, string? host, int? port, string? database, int migrationsApplied, string? latestMigration);

    [LoggerMessage(Level = LogLevel.Information, Message = "Database ready {Provider} {File} {MigrationsApplied} {LatestMigration}")]
    private static partial void FileReady(ILogger logger, string? provider, string? file, int migrationsApplied, string? latestMigration);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sign-in methods {Password} {SingleSignOn} {IssuerHost}")]
    private static partial void SignInMethods(ILogger logger, string password, string singleSignOn, string? issuerHost);

    [LoggerMessage(Level = LogLevel.Information, Message = "Data directory {DataDir} {SignInKeysKept}")]
    private static partial void DataDirectory(ILogger logger, string dataDir, string signInKeysKept);

    [LoggerMessage(Level = LogLevel.Information, Message = "Listening {Ports}")]
    private static partial void Listening(ILogger logger, string ports);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The start-up summary could not be written {FailureType}")]
    private static partial void CouldNotWrite(ILogger logger, string failureType);
}
