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
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using BudgetRow = Budgeting.Api.Budgets.Budget;

namespace Budgeting.Api.Tests;

/// <summary>
/// Runs the real API in memory against a private database. One instance per test class.
/// The database is in-memory sqlite, unless the TEST_POSTGRES environment variable holds a Postgres
/// connection string, in which case each host gets its own throwaway Postgres database (used in CI): a copy of a
/// template migrated once per run, see <see cref="PostgresTestDatabases"/>.
/// By default every request is signed in as a fixed test admin with no user row, so feature tests need no sign-in
/// step, and the host has one budget, <see cref="DefaultBudgetId"/>, that <see cref="TestApi"/> works in. A request
/// carrying <see cref="UserHeader"/> is signed in as that real user instead (an admin only if the row says so).
/// Sign-in tests set <see cref="UseTestAuth"/> to false to exercise the real schemes; such a host has no budget
/// until first-run set-up makes one.
/// </summary>
public sealed class TestHost : WebApplicationFactory<Program>
{
    public static readonly Guid TestUserId = Guid.Parse("00000000-0000-0000-0000-0000000000aa");

    /// <summary>The budget every test host with test sign-in starts with.</summary>
    public static readonly Guid DefaultBudgetId = Guid.Parse("00000000-0000-0000-0000-00000000b0d6");

    /// <summary>Honoured only by this host's test sign-in: sign the request in as the user with this id.</summary>
    public const string UserHeader = "X-Test-User";

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly string? _postgres = PostgresTestDatabases.Server;
    private readonly string _postgresDatabase = "t_" + Guid.NewGuid().ToString("N");
    private readonly object _postgresLock = new();
    private bool _postgresCreated;

    /// <summary>
    /// Creates this host's database once, before the app's start-up runs. A host and the factories derived from it
    /// (<c>WithWebHostBuilder</c>) share it.
    /// </summary>
    private void EnsurePostgresDatabase()
    {
        lock (_postgresLock)
        {
            if (_postgresCreated) return;
            PostgresTestDatabases.Create(_postgresDatabase);
            _postgresCreated = true;
        }
    }

    public bool UseTestAuth { get; init; } = true;

    /// <summary>Interceptors on every context the app makes, for tests that interleave two requests by hand. Add before the first client.</summary>
    public List<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor> Interceptors { get; } = new();

    /// <summary>More options on every context the app makes (a replaced EF Core service, for a counting test). Add before the first client.</summary>
    public List<Action<DbContextOptionsBuilder>> ContextOptions { get; } = new();

    /// <summary>The running version this host reports, in place of the build's own (docs/SPEC.md 4.36). Set before the first client.</summary>
    public Budgeting.Api.About.RunningVersion? Running { get; init; }

    /// <summary>Extra settings for this host, for example OIDC or sign-in options.</summary>
    public Dictionary<string, string?> Settings { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        _connection.Open();
        if (_postgres is not null) EnsurePostgresDatabase();
        builder.UseEnvironment("Testing");
        foreach (var (key, value) in Settings) builder.UseSetting(key, value);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.AddDbContext<AppDbContext>(o =>
            {
                if (_postgres is null) o.UseSqlite(_connection).AddInterceptors(Interceptors);
                else o.UseNpgsql(PostgresTestDatabases.HostConnectionString(_postgresDatabase)).AddInterceptors(Interceptors);
                foreach (var configure in ContextOptions) configure(o);
            });

            // No test reaches openfeed: one that needs it swaps StubOpenfeed in through the factory (docs/SPEC.md 4.18).
            services.AddSingleton<Budgeting.Api.BankFeed.BankFeedHttpHandlerFactory, BankFeed.NoOpenfeedFactory>();
            // Nor does any host pull on its own: the schedule would run against the shared database while a test does.
            // BankFeedScheduleTests starts one by hand, on a clock it moves.
            foreach (var schedule in services.Where(d => d.ImplementationType == typeof(Budgeting.Api.BankFeed.BankFeedSchedule)).ToList())
                services.Remove(schedule);

            // Nor GitHub (docs/SPEC.md 4.36): no host runs the release check, and a request to GitHub fails the test that made it.
            services.AddSingleton<Budgeting.Api.About.GitHubHttpHandlerFactory, About.NoGitHubFactory>();
            foreach (var check in services.Where(d => d.ImplementationType == typeof(Budgeting.Api.About.UpdateCheck)).ToList())
                services.Remove(check);
            if (Running is not null) services.AddSingleton(Running);

            if (!UseTestAuth) return;
            services.AddHostedService<DefaultBudgetSeeder>();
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

    /// <summary>
    /// Run code against the database directly, for arranging or asserting, working in <paramref name="budgetId"/>
    /// (the default budget if omitted). To check rows are gone, read with <c>IgnoreQueryFilters</c>: a missing or
    /// wrong budget reads as empty, so a filtered check could pass without testing anything.
    /// </summary>
    public Task WithDbAsync(Func<AppDbContext, Task> action, Guid? budgetId = null) => InBudgetAsync(Services, action, budgetId);

    internal static async Task InBudgetAsync(IServiceProvider services, Func<AppDbContext, Task> action, Guid? budgetId)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(budgetId ?? DefaultBudgetId);
        await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// <summary>A client whose every request is signed in as this real user (test sign-in only).</summary>
    public static HttpClient As(HttpClient client, Guid userId)
    {
        client.DefaultRequestHeaders.Add(UserHeader, userId.ToString());
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        _connection.Dispose();
        lock (_postgresLock)
        {
            if (!_postgresCreated) return;
            PostgresTestDatabases.Drop(_postgresDatabase);
            _postgresCreated = false;
        }
    }

    /// <summary>Creates the default budget once the schema exists.</summary>
    private sealed class DefaultBudgetSeeder(IServiceProvider services) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.Set<BudgetRow>().AnyAsync(b => b.Id == DefaultBudgetId, cancellationToken)) return;
            var budget = BudgetRow.Create("Test budget", DateTimeOffset.UtcNow);
            budget.Id = DefaultBudgetId;
            db.Add(budget);
            await db.SaveChangesAsync(cancellationToken);
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Test";

        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers.TryGetValue(UserHeader, out var header))
            {
                // As cookie validation does: the user row is read on every request, and a missing or disabled user is refused.
                if (!Guid.TryParse(header.ToString(), out var userId)) return AuthenticateResult.Fail("Bad test user.");
                var db = Context.RequestServices.GetRequiredService<AppDbContext>();
                var user = await db.Set<Budgeting.Api.Auth.User>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId);
                if (user is null || user.IsDisabled) return AuthenticateResult.Fail("No such test user.");
                var principal = Budgeting.Api.Auth.AuthPrincipal.Create(user);
                return AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName));
            }

            var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, TestUserId.ToString()),
                new Claim(ClaimTypes.Name, "tester"),
                new Claim(ClaimTypes.Role, "admin"),
            ], SchemeName);
            return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
        }
    }
}
