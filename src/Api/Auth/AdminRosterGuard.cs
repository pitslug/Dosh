using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>
/// Serialises changes that could take an enabled administrator away (docs/SPEC.md 4.1d). Whether a request holds is
/// decided from its body alone, never from a user row. A holding request calls <see cref="HoldAsync"/> before it reads any
/// user row its decision rests on; its one save then always writes the roster row with the revision read here in its
/// <c>WHERE</c>, so of two holding requests that read the same revision the second to save fails, and the endpoint
/// answers <see cref="Conflict"/>. Nothing else raises the revision.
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

    public static IResult Conflict() =>
        AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Administrators changed",
            "The administrators changed while you were doing that. Nothing was saved; try again.");
}
