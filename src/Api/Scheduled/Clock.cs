using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Budgeting.Api.Scheduled;

/// <summary>
/// "Today" for the budget, scheduled items and expected rows. Always read from the registered
/// <see cref="TimeProvider"/> so tests can fix the date; the engine itself takes today as a parameter.
/// </summary>
public static class Clock
{
    /// <summary>Registers the system clock unless something (a test host) has registered another.</summary>
    public static void AddDefaultClock(this IServiceCollection services) => services.TryAddSingleton(TimeProvider.System);

    /// <summary>Today's date in the clock's local time zone (the container's <c>TZ</c>).</summary>
    public static DateOnly Today(this TimeProvider clock) => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
}
