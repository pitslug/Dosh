using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>How long a session may last and how many one person keeps (docs/SPEC.md 4.1d).</summary>
public static class SessionRules
{
    /// <summary>A session ends this long after it started, however much it is used. Compared in memory, never in SQL.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(90);

    /// <summary>Pruning keeps at most this many sessions of the signed-in person, counting the signed-in one.</summary>
    public const int MaxPerUser = 20;

    /// <summary>True when a session that started at <paramref name="createdAt"/> has run its full course by <paramref name="now"/>.</summary>
    public static bool IsExpired(DateTimeOffset createdAt, DateTimeOffset now) => now - createdAt >= MaxAge;
}

/// <summary>
/// Server-side sessions (docs/SPEC.md 4.1d). <see cref="Start"/> is the only code that adds a <see cref="Session"/> row
/// and the only code that sets <see cref="User.LastSignedInAt"/>. Outside the two sign-out endpoints, rows are removed only
/// by <see cref="RemoveAsync"/>, on its own scope and context, which tolerates a row already gone and never throws.
/// </summary>
public sealed class SessionStore(IServiceScopeFactory scopes, TimeProvider time, ILoggerFactory loggers)
{
    /// <summary>Attempts made by <see cref="RemoveAsync"/>: the first save and at most five more after conflicts.</summary>
    private const int MaxRetries = 5;

    private ILogger Logger => loggers.CreateLogger(AppEvents.SignInCategory);

    /// <summary>
    /// Adds a new session for <paramref name="user"/> to <paramref name="db"/> without saving, and sets the user's
    /// <see cref="User.LastSignedInAt"/> to the same moment. Called before the one save of every path that signs someone in.
    /// Returns the session id for the ticket.
    /// </summary>
    public static Guid Start(AppDbContext db, User user, DateTimeOffset now)
    {
        var at = Timestamps.ToMicroseconds(now);
        var session = new Session { UserId = user.Id, CreatedAt = at };
        db.Add(session);
        user.LastSignedInAt = at;
        return session.Id;
    }

    /// <summary>The ids of every session row of <paramref name="userId"/> except <paramref name="except"/>.</summary>
    public static Task<List<Guid>> IdsOfAsync(AppDbContext db, Guid userId, Guid? except, CancellationToken ct) =>
        db.Set<Session>().AsNoTracking().Where(s => s.UserId == userId && s.Id != except).Select(s => s.Id).ToListAsync(ct);

    /// <summary>
    /// Removes the rows with these ids on its own scope and context, with no explicit transaction. A row already gone is
    /// tolerated: after a conflict it reads which rows still exist and saves those again, at most five more times. Anything that
    /// still fails is logged as <c>SessionRemovalFailed</c> and swallowed. Returns how many rows it removed.
    /// </summary>
    public async Task<int> RemoveAsync(IReadOnlyCollection<Guid> ids)
    {
        if (ids.Count == 0) return 0;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var id in ids.Distinct()) db.Entry(new Session { Id = id }).State = EntityState.Deleted;

            for (var attempt = 0; ; attempt++)
            {
                var pending = db.ChangeTracker.Entries<Session>().Count(e => e.State == EntityState.Deleted);
                try
                {
                    await db.SaveChangesAsync(CancellationToken.None);
                    return pending;
                }
                catch (DbUpdateConcurrencyException) when (attempt < MaxRetries)
                {
                    // A conflict names only the one command that failed, not every missing row: read which rows still
                    // exist and try again with those alone.
                    var pendingIds = db.ChangeTracker.Entries<Session>().Where(e => e.State == EntityState.Deleted).Select(e => e.Entity.Id).ToList();
                    var stillThere = (await db.Set<Session>().AsNoTracking().Where(s => pendingIds.Contains(s.Id)).Select(s => s.Id).ToListAsync(CancellationToken.None)).ToHashSet();
                    foreach (var entry in db.ChangeTracker.Entries<Session>().Where(e => e.State == EntityState.Deleted && !stillThere.Contains(e.Entity.Id)).ToList())
                        entry.State = EntityState.Detached;
                }
            }
        }
        catch (Exception ex)
        {
            AppEvents.SessionRemovalFailed(Logger, ex.GetType().Name, ids.Count);
            return 0;
        }
    }

    /// <summary>
    /// Runs after every new or re-issued session. Reads every row (id, user and start only) on its own context, and removes
    /// anyone's rows that have run their full course, and the signed-in person's rows beyond the newest
    /// <see cref="SessionRules.MaxPerUser"/> counting <paramref name="keep"/>, which it never removes.
    /// </summary>
    public async Task PruneAsync(Guid userId, Guid keep)
    {
        List<(Guid Id, Guid UserId, DateTimeOffset CreatedAt)> rows;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            rows = (await db.Set<Session>().AsNoTracking().Select(s => new { s.Id, s.UserId, s.CreatedAt }).ToListAsync())
                .Select(s => (s.Id, s.UserId, s.CreatedAt)).ToList();
        }
        catch (Exception ex)
        {
            AppEvents.SessionRemovalFailed(Logger, ex.GetType().Name, 0);
            return;
        }

        var now = time.GetUtcNow();
        var expired = rows.Where(r => SessionRules.IsExpired(r.CreatedAt, now)).Select(r => r.Id);
        var beyondLimit = rows.Where(r => r.UserId == userId && r.Id != keep)
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id)
            .Skip(SessionRules.MaxPerUser - 1)
            .Select(r => r.Id);
        var remove = expired.Concat(beyondLimit).Where(id => id != keep).Distinct().ToList();
        if (remove.Count > 0) await RemoveAsync(remove);
    }
}
