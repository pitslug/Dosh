using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>
/// Serialises changes that could take an enabled administrator away (docs/SPEC.md 4.1d). Whether a request holds is
/// decided from its body alone, never from a user row. A holding request calls <see cref="HoldAsync"/> before it reads any
/// user row its decision rests on; its one save then always writes the roster row with the revision read here in its
/// <c>WHERE</c>, so of two holding requests that read the same revision the second to save fails, and the endpoint
/// answers <see cref="Conflict"/>. Nothing else raises the revision.
/// <para>
/// A grant (a request that adds a way in: making an admin, re-enabling, setting a password, creating a user) calls
/// <see cref="CheckAsync"/> instead, before it reads the acting user again (<see cref="ActingAdminAsync"/>): its save then
/// writes the roster row with the revision read and leaves it unchanged, so a take-away of the acting admin that saved
/// after the read makes the grant fail (409), one that saved before it is seen by the re-read, and two grants never clash.
/// </para>
/// </summary>
public static class AdminRosterGuard
{
    /// <summary>True when a <c>PATCH /users/{id}</c> body could take an administrator away: it demotes or disables.</summary>
    public static bool Holds(bool? isAdmin, bool? isDisabled) => isAdmin == false || isDisabled == true;

    /// <summary>
    /// Loads the roster row, tracked, and raises its revision by one in memory. A missing row fails closed: this throws
    /// and the request saves nothing. It never creates the row.
    /// </summary>
    public static async Task HoldAsync(AppDbContext db, CancellationToken ct)
    {
        var roster = await db.Set<AdminRoster>().SingleOrDefaultAsync(r => r.Id == AdminRoster.RowId, ct)
            ?? throw new InvalidOperationException("The administrator roster row is missing, so a change that could take an administrator away is refused.");
        roster.Revision++;
    }

    /// <summary>
    /// Loads the roster row, tracked, and marks its revision for the next save unchanged: the save writes it with the revision
    /// read here in its <c>WHERE</c> and raises nothing. A missing row fails closed, as <see cref="HoldAsync"/> does.
    /// </summary>
    public static async Task CheckAsync(AppDbContext db, CancellationToken ct)
    {
        var roster = await db.Set<AdminRoster>().SingleOrDefaultAsync(r => r.Id == AdminRoster.RowId, ct)
            ?? throw new InvalidOperationException("The administrator roster row is missing, so a change that adds a way in is refused.");
        db.Entry(roster).Property(r => r.Revision).IsModified = true;
    }

    /// <summary>
    /// Null when the acting user, read now, is still an enabled administrator; otherwise <see cref="Conflict"/> (they were
    /// demoted or disabled after the request was signed in). Called after <see cref="HoldAsync"/> or <see cref="CheckAsync"/>.
    /// </summary>
    public static async Task<IResult?> ActingAdminAsync(HttpContext http, AppDbContext db, CancellationToken ct)
    {
        if (AuthPrincipal.UserId(http.User) is not { } actingId) return Results.Unauthorized();
        var acting = await db.Set<User>().AsNoTracking().Where(u => u.Id == actingId).Select(u => new { u.IsAdmin, u.IsDisabled }).SingleOrDefaultAsync(ct);
        if (acting is null) return Results.Unauthorized();
        return acting.IsAdmin && !acting.IsDisabled ? null : Conflict();
    }

    public static IResult Conflict() =>
        AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Administrators changed",
            "The administrators changed while you were doing that. Nothing was saved; try again.");
}
