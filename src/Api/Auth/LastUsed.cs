using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>
/// The day each person last used the app (docs/SPEC.md 4.1d, "Last day used"; owner, 5 December 2026: only the day matters).
/// For a person, called only by cookie validation, after it has accepted the session and with the user row it already read, so a request
/// on a day already recorded costs nothing. Otherwise it sends one conditional update of <see cref="User.LastUsedOn"/>
/// alone, which moves the day only forward. Every request that read the row before the day's first update committed sends
/// that update too; only the first changes the row and the rest change nothing. The update reads and raises no concurrency
/// token (<see cref="User.PasswordRevision"/> is untouched), so it never makes another write to the
/// row clash. It never fails or holds up the request it rides on: a failure is logged with the user id and the
/// exception's type name only, and the request carries on. On sqlite it runs on a context of its own scope (the same
/// registration, so the same database), never the request's, and waits at most one second for another connection's write
/// lock (docs/SPEC.md 4.33), so the request's own context keeps its timeout. On Postgres it uses the request's context.
/// </summary>
public static class LastUsed
{
    /// <summary>Records <paramref name="today"/> for the user unless <paramref name="stored"/> (the day their row held when read) is already today or later.</summary>
    public static async Task WriteTodayAsync(IServiceProvider services, Guid userId, DateOnly? stored, DateOnly today)
    {
        if (stored is { } day && day >= today) return;
        // Nothing whose failure is swallowed runs inside an open transaction (Postgres would abort it). Cookie validation
        // runs before any handler opens one, so this only guards against a future caller.
        var requestDb = services.GetRequiredService<AppDbContext>();
        if (requestDb.Database.CurrentTransaction is not null) return;
        var sqlite = requestDb.Database.IsSqlite();
        try
        {
            await using var scope = sqlite ? services.CreateAsyncScope() : (AsyncServiceScope?)null;
            var db = scope?.ServiceProvider.GetRequiredService<AppDbContext>() ?? requestDb;
            if (sqlite) db.Database.SetCommandTimeout(1);
            await db.Set<User>()
                .Where(u => u.Id == userId && (u.LastUsedOn == null || u.LastUsedOn < today))
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.LastUsedOn, today), CancellationToken.None);
        }
        catch (Exception ex)
        {
            var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(AppEvents.SignInCategory);
            AppEvents.LastUsedNotRecorded(logger, userId, ex.GetType().Name);
        }
    }

    /// <summary>
    /// The same for an assistant's key (docs/SPEC.md 4.40): one conditional update, forward only, on a context of its own scope,
    /// since the request's own may write nothing. It names the key's hash as well as its budget, so a request on a key that has
    /// since been replaced never marks the new one as used.
    /// </summary>
    public static async Task WriteAssistantTodayAsync(IServiceProvider services, Assistant.AssistantKey key, DateOnly today)
    {
        if (key.LastUsedOn is { } day && day >= today) return;
        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (db.Database.IsSqlite()) db.Database.SetCommandTimeout(1);
            await db.Set<Assistant.AssistantKey>()
                .Where(k => k.BudgetId == key.BudgetId && k.KeyHash == key.KeyHash && (k.LastUsedOn == null || k.LastUsedOn < today))
                .ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedOn, today), CancellationToken.None);
        }
        catch (Exception ex)
        {
            var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(AppEvents.AssistantCategory);
            AppEvents.AssistantLastUsedNotRecorded(logger, key.BudgetId, ex.GetType().Name);
        }
    }
}
