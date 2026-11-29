using System.Security.Claims;
using System.Text.Encodings.Web;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Tests;

/// <summary>
/// Runs the real API in memory against a private database. One instance per test class.
/// The database is in-memory sqlite, unless the TEST_POSTGRES environment variable holds a Postgres
/// connection string, in which case each host gets its own throwaway Postgres database (used in CI).
/// By default every request is signed in as a fixed test user, so feature tests need no sign-in step.
/// Sign-in tests set <see cref="UseTestAuth"/> to false to exercise the real schemes.
/// </summary>
public sealed class TestHost : WebApplicationFactory<Program>
{
    public static readonly Guid TestUserId = Guid.Parse("00000000-0000-0000-0000-0000000000aa");

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly string? _postgres = Environment.GetEnvironmentVariable("TEST_POSTGRES");
    private readonly string _postgresDatabase = "t_" + Guid.NewGuid().ToString("N");

    private string PostgresConnectionString(string database) =>
        new Npgsql.NpgsqlConnectionStringBuilder(_postgres) { Database = database, Pooling = false }.ConnectionString;

    public bool UseTestAuth { get; init; } = true;

    /// <summary>Extra settings for this host, for example OIDC or sign-in options.</summary>
    public Dictionary<string, string?> Settings { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        _connection.Open();
        builder.UseEnvironment("Testing");
        foreach (var (key, value) in Settings) builder.UseSetting(key, value);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            if (string.IsNullOrWhiteSpace(_postgres)) services.AddDbContext<AppDbContext>(o => o.UseSqlite(_connection));
            else services.AddDbContext<AppDbContext>(o => o.UseNpgsql(PostgresConnectionString(_postgresDatabase)));

            if (!UseTestAuth) return;
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
            services.PostConfigure<AuthenticationOptions>(o =>
            {
                o.DefaultScheme = TestAuthHandler.SchemeName;
                o.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                o.DefaultChallengeScheme = TestAuthHandler.SchemeName;
            });
        });
    }

    /// <summary>Every client sends the header the cross-site request guard requires.</summary>
    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);
        client.DefaultRequestHeaders.Add("X-Requested-With", "fetch");
    }

    /// <summary>Run code against the database directly, for arranging or asserting.</summary>
    public async Task WithDbAsync(Func<AppDbContext, Task> action)
    {
        await using var scope = Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        _connection.Dispose();
        if (string.IsNullOrWhiteSpace(_postgres)) return;
        using var admin = new Npgsql.NpgsqlConnection(PostgresConnectionString("postgres"));
        admin.Open();
        using var drop = admin.CreateCommand();
        drop.CommandText = $"DROP DATABASE IF EXISTS \"{_postgresDatabase}\" WITH (FORCE)";
        drop.ExecuteNonQuery();
    }

    private sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, TestUserId.ToString()),
                new Claim(ClaimTypes.Name, "tester"),
                new Claim(ClaimTypes.Role, "admin"),
            ], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
