using System.Text.Json;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Budget;

/// <summary>A clock stuck at midday UTC on one date, so "today" is fixed.</summary>
public sealed class FixedClock(DateOnly today) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => new(today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

/// <summary>
/// A fresh API with its own empty database and a fixed today. Budget figures are global (Unallocated, funded
/// ahead), so each budget test gets a whole database to itself instead of sharing a class fixture.
/// </summary>
public sealed class FixedDateApp : IDisposable
{
    private readonly TestHost _host = new();
    private readonly WebApplicationFactory<Program> _factory;

    /// <param name="today">The fixed date, yyyy-MM-dd.</param>
    /// <param name="interceptors">Interceptors on every context the app makes, added before the first client.</param>
    public FixedDateApp(string today, params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors)
        : this(new FixedClock(DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture)), interceptors)
    {
    }

    /// <param name="clock">The app's clock, for a test that moves today itself.</param>
    /// <param name="interceptors">Interceptors on every context the app makes, added before the first client.</param>
    public FixedDateApp(TimeProvider clock, params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors)
        : this(clock, _ => { }, interceptors)
    {
    }

    /// <param name="clock">The app's clock.</param>
    /// <param name="services">Changes to the app's services.</param>
    /// <param name="interceptors">Interceptors on every context the app makes, added before the first client.</param>
    public FixedDateApp(TimeProvider clock, Action<IServiceCollection> services, params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors)
    {
        _host.Interceptors.AddRange(interceptors);
        _factory = _host.WithWebHostBuilder(b => b.ConfigureServices(s => { s.AddSingleton<TimeProvider>(clock); services(s); }));
        Api = new TestApi(_factory.CreateClient());
    }

    public TestApi Api { get; }

    public IServiceProvider Services => _factory.Services;

    /// <summary>A client signed in as this real user (see <see cref="TestHost.UserHeader"/>).</summary>
    public HttpClient ClientAs(Guid userId) => TestHost.As(_factory.CreateClient(), userId);

    /// <summary>As <see cref="TestHost.WithDbAsync"/>: works in <paramref name="budgetId"/>, the default budget if omitted.</summary>
    public Task WithDbAsync(Func<AppDbContext, Task> action, Guid? budgetId = null) =>
        TestHost.InBudgetAsync(_factory.Services, action, budgetId);

    // ---- Small helpers shared by the budget and scheduled-item tests ----

    public async Task<Guid> Category(string name, string? group = null) => await Api.NewCategory(name);

    public async Task SetNeed(Guid categoryId, string kind, long amountCents) =>
        await Api.Ok(Api.Put($"/api/categories/{categoryId}/need", new { kind, amountCents }));

    public async Task<JsonElement> CreateScheduled(object body) => await Api.Ok(Api.Post("/api/scheduled-items", body));

    public async Task<Guid> MonthlyBill(string name, Guid categoryId, long amountCents, int day, string startDate) =>
        (await CreateScheduled(new
        {
            kind = "bill", name, amountCents, categoryId, startDate,
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = day },
        })).Id();

    public async Task Allocate(string month, Guid categoryId, long cents) =>
        await Api.Ok(Api.Put($"/api/budget/{month}/categories/{categoryId}", new { allocatedCents = cents }));

    public async Task<JsonElement> Month(string month, string query = "") => await Api.Get($"/api/budget/{month}{query}");

    /// <summary>
    /// Marks a category hidden in the database, holding whatever it holds: a shape no write makes now (Hide clears a category out
    /// first; owner, 21 December 2026) but that data hidden before then, or a later allocation, can still have.
    /// </summary>
    public Task HideHoldingMoneyAsync(params Guid[] categoryIds) => WithDbAsync(async db =>
    {
        foreach (var category in await db.Set<Budgeting.Api.Categories.Category>().Where(c => categoryIds.Contains(c.Id)).ToListAsync()) category.IsHidden = true;
        await db.SaveChangesAsync();
    });

    public void Dispose()
    {
        _factory.Dispose();
        _host.Dispose();
    }
}

public static class BudgetJson
{
    /// <summary>Every category and line item in the month, at any depth.</summary>
    public static IEnumerable<JsonElement> AllCategories(this JsonElement month) =>
        month.GetProperty("groups").EnumerateArray()
            .SelectMany(g => g.GetProperty("categories").EnumerateArray())
            .SelectMany(c => c.GetProperty("items").EnumerateArray().Prepend(c));

    /// <summary>Only the leaves: categories with no line items, and line items.</summary>
    public static IEnumerable<JsonElement> Leaves(this JsonElement month) =>
        month.AllCategories().Where(c => c.GetProperty("items").GetArrayLength() == 0);

    public static JsonElement CategoryIn(this JsonElement month, Guid id) => month.AllCategories().Single(c => c.Id() == id);

    public static JsonElement Figures(this JsonElement month, Guid id) => month.CategoryIn(id).GetProperty("figures");
}
