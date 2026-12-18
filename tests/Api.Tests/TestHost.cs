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
/// The database is in-memory sqlite, a copy of a template the sqlite migrations built once per run
/// (<see cref="SqliteTestDatabases"/>, on <see cref="SqliteAppDbContext"/>), unless the TEST_POSTGRES environment variable holds a Postgres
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

    /// <summary>The sqlite file of a host made by <see cref="OnSqliteFile"/>, or null for the default private database.</summary>
    private string? _sqliteFile;

    /// <summary>
    /// For each started host on a file: done when its stopped callbacks, the clean stop's checkpoint among them, have run.
    /// Disposing a factory stops the host while the program's own run stops it too, and the stop that reaches the stopped
    /// callbacks second returns without waiting for them; <see cref="Dispose"/> waits here, so a test can remove the file.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentBag<Task> _fileHostsStopped = new();

    /// <summary>
    /// A host that runs the app's real start-up, with the app's own database registration, against the sqlite file at
    /// <paramref name="path"/> (created if missing), keeping every removal and stub of the default host. For tests of
    /// start-up and of real files (docs/SPEC.md 4.33); the connection is not pooled, so the file can be removed after.
    /// <see cref="Interceptors"/> and <see cref="ContextOptions"/> apply here too, on top of the app's own configuration.
    /// </summary>
    public static TestHost OnSqliteFile(string path, bool useTestAuth = true) => new() { _sqliteFile = path, UseTestAuth = useTestAuth };

    public bool UseTestAuth { get; init; } = true;

    /// <summary>Interceptors on every context the app makes, for tests that interleave two requests by hand. Add before the first client.</summary>
    public List<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor> Interceptors { get; } = new();

    /// <summary>More options on every context the app makes (a replaced EF Core service, for a counting test). Add before the first client.</summary>
    public List<Action<DbContextOptionsBuilder>> ContextOptions { get; } = new();

    /// <summary>The running version this host reports, in place of the build's own (docs/SPEC.md 4.36). Set before the first client.</summary>
    public Budgeting.Api.About.RunningVersion? Running { get; init; }

    /// <summary>The tray to ask for Install (docs/SPEC.md 4.36), in place of the named event. Set before the first client.</summary>
    public Budgeting.Api.About.IUpdateSignal? UpdateSignal { get; init; }

    /// <summary>The tray to ask for Check for updates (docs/SPEC.md 4.36), in place of the named event. Set before the first client.</summary>
    public Budgeting.Api.About.IUpdateCheckSignal? CheckSignal { get; init; }

    /// <summary>Extra settings for this host, for example OIDC or sign-in options.</summary>
    public Dictionary<string, string?> Settings { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var postgres = _sqliteFile is null ? _postgres : null;
        if (_sqliteFile is null && _connection.State != System.Data.ConnectionState.Open)
        {
            _connection.Open();
            // A copy of the migrated template (docs/SPEC.md 4.33): start-up finds nothing to apply.
            if (postgres is null) SqliteTestDatabases.CopyTemplateInto(_connection);
        }
        if (postgres is not null) EnsurePostgresDatabase();
        builder.UseEnvironment("Testing");
        // Code that branches on the provider sees the truth; a file host uses the app's own registration on its file.
        // On Postgres it is named too, so an ambient DB_PROVIDER=sqlite cannot flip the app's registration.
        builder.UseSetting("DB_PROVIDER", postgres is null ? "sqlite" : "postgres");
        if (_sqliteFile is not null)
            builder.UseSetting("DB_SQLITE", new SqliteConnectionStringBuilder { DataSource = _sqliteFile, Pooling = false }.ConnectionString);
        foreach (var (key, value) in Settings) builder.UseSetting(key, value);
        builder.ConfigureServices(services =>
        {
            // First, so it starts first and its stopped callback runs last (they run in reverse order).
            if (_sqliteFile is not null)
                services.Insert(0, ServiceDescriptor.Singleton<IHostedService>(sp =>
                    new StoppedWatch(sp.GetRequiredService<IHostApplicationLifetime>(), _fileHostsStopped)));

            if (_sqliteFile is null && postgres is null)
            {
                // AddDbContext only adds what is missing, so the app's own context and options go first.
                services.RemoveAll<AppDbContext>();
                services.RemoveAll<DbContextOptions>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<DbContextOptions<SqliteAppDbContext>>();
                services.AddDbContext<AppDbContext, SqliteAppDbContext>(o =>
                {
                    o.UseSqlite(_connection).AddInterceptors(Interceptors);
                    foreach (var configure in ContextOptions) configure(o);
                });
            }
            else if (_sqliteFile is not null && (Interceptors.Count > 0 || ContextOptions.Count > 0))
            {
                // The app's own registration on its file, with this host's interceptors and options added to it.
                services.RemoveAll<AppDbContext>();
                services.RemoveAll<DbContextOptions>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<DbContextOptions<SqliteAppDbContext>>();
                services.AddDbContext<AppDbContext, SqliteAppDbContext>((sp, o) =>
                {
                    DatabaseSetup.Configure(o, sp.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>());
                    o.AddInterceptors(Interceptors);
                    foreach (var configure in ContextOptions) configure(o);
                });
            }
            else if (_sqliteFile is null)
            {
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.AddDbContext<AppDbContext>(o =>
                {
                    o.UseNpgsql(PostgresTestDatabases.HostConnectionString(_postgresDatabase)).AddInterceptors(Interceptors);
                    foreach (var configure in ContextOptions) configure(o);
                });
            }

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
            if (UpdateSignal is not null) services.AddSingleton(UpdateSignal);
            if (CheckSignal is not null) services.AddSingleton(CheckSignal);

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
        foreach (var stopped in _fileHostsStopped)
            stopped.Wait(TimeSpan.FromSeconds(30)); // the test's own wait for its own host, not a timeout in the app
        _connection.Dispose();
        lock (_postgresLock)
        {
            if (!_postgresCreated) return;
            PostgresTestDatabases.Drop(_postgresDatabase);
            _postgresCreated = false;
        }
    }

    private sealed class StoppedWatch(IHostApplicationLifetime lifetime, System.Collections.Concurrent.ConcurrentBag<Task> stops) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lifetime.ApplicationStopped.Register(() => stopped.TrySetResult());
            stops.Add(stopped.Task);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Creates the default budget once the schema exists.</summary>
    private sealed class DefaultBudgetSeeder(IServiceProvider services) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.Set<BudgetRow>().AnyAsync(b => b.Id == DefaultBudgetId, cancellationToken)) return;
            // Dated, not the wall clock's: a budget made from 20 December 2026 gets Getting started (docs/SPEC.md 4.38), and the
            // suite must not change with the calendar. A test about a new budget sets its own (GettingStartedKit).
            var budget = BudgetRow.Create("Test budget", new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));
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
