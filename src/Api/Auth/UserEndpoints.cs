using Budgeting.Api.Budgets;
using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>The admin-only <c>/api/users</c> endpoints (docs/SPEC.md 4.1).</summary>
public static class UserEndpoints
{
    public sealed record UserResponse(Guid Id, string Username, string DisplayName, bool IsAdmin, bool IsDisabled, bool HasPassword, bool HasOidc, DateTimeOffset? LastSignedInAt,
        IReadOnlyList<BudgetGrant> Budgets, DateOnly? LastUsedOn, bool HasSecondFactor)
    {
        /// <summary><c>hasOidc</c> is true only for a link under the current issuer: a link under an old issuer no longer lets anyone in.</summary>
        /// <remarks><c>hasSecondFactor</c> is true while the person has two-step sign-in on (4.45), whether or not password sign-in is.
        /// <c>budgets</c> are the budgets the user has been given and the access to each (docs/SPEC.md 4.10, 4.39). An admin sees every budget whatever this holds.</remarks>
        public static UserResponse From(User u, SignInSnapshot settings, IReadOnlyList<BudgetGrant> budgets, bool hasSecondFactor) =>
            new(u.Id, u.Username, u.DisplayName, u.IsAdmin, u.IsDisabled, u.PasswordHash is not null, settings.HasCurrentLink(u), u.LastSignedInAt, budgets, u.LastUsedOn, hasSecondFactor);
    }

    /// <summary><c>currentPassword</c> is the acting admin's own password, the fresh-sign-in proof every create needs.</summary>
    public sealed record CreateUserRequest(string? Username, string? DisplayName, string? Password, bool IsAdmin, string? CurrentPassword);

    /// <summary><c>currentPassword</c> is the acting admin's own password, needed when setting a password, granting admin or re-enabling.</summary>
    public sealed record UpdateUserRequest(string? DisplayName, bool? IsAdmin, bool? IsDisabled, string? Password, string? CurrentPassword);

    public static void Map(IEndpointRouteBuilder api)
    {
        var users = api.MapGroup("/users").RequireAuthorization(AuthNames.AdminPolicy);
        users.MapGet("", ListAsync);
        users.MapPost("", CreateAsync);
        users.MapPatch("/{id:guid}", UpdateAsync);
    }

    private static async Task<List<UserResponse>> ListAsync(AppDbContext db, SignInSettingsService settings, CancellationToken ct)
    {
        var users = await db.Set<User>().AsNoTracking().OrderBy(u => u.NormalisedUsername).ToListAsync(ct);
        var current = settings.Current;
        var withSecondFactor = await SecondFactorService.WhoHasItOnAsync(db, ct);
        var access = (await db.Set<BudgetAccess>().AsNoTracking().ToListAsync(ct)).ToLookup(a => a.UserId);
        return users.Select(u => UserResponse.From(u, current, BudgetGrants.InOrder(access[u.Id], a => BudgetGrant.Of(a.BudgetId, a.CanEdit)), withSecondFactor.Contains(u.Id))).ToList();
    }

    private static async Task<IResult> CreateAsync(CreateUserRequest body, HttpContext http, AppDbContext db, PasswordHasher hasher, PasswordHashingGate gate,
        SignInSettingsService settings, FreshSignIn fresh, CancellationToken ct)
    {
        var error = UsernameRules.ValidateUsername(body.Username)
            ?? UsernameRules.ValidateDisplayName(body.DisplayName)
            ?? (body.Password is null ? null : UsernameRules.ValidateNewPassword(body.Password, body.Username, body.DisplayName));
        if (error is not null) return AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Check the details", error);

        // Every new user is a new way in (a password, or an admin), so creating one needs a fresh sign-in, and the acting
        // admin must still be one when it saves: the roster is read first, then the acting user again (AdminRosterGuard).
        await AdminRosterGuard.CheckAsync(db, ct);
        if (await AdminRosterGuard.ActingAdminAsync(http, db, ct) is { } demoted) return demoted;
        if (await RequireFreshSignInAsync(http, db, settings, fresh, FreshStrength.Fresh, body.CurrentPassword, ct) is { } refused) return refused;
        string? hash = null;
        if (body.Password is not null)
        {
            var (ran, result) = await gate.TryRunAsync(() => hasher.Hash(body.Password), ct);
            if (!ran) return AuthEndpoints.Busy();
            hash = result;
        }

        var user = new User
        {
            DisplayName = body.DisplayName!.Trim(),
            PasswordHash = hash,
            IsAdmin = body.IsAdmin,
        };
        user.SetUsername(body.Username!);

        if (await db.Set<User>().AnyAsync(u => u.NormalisedUsername == user.NormalisedUsername, ct)) return UsernameTaken();
        db.Add(user);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear(); // the administrators changed after the roster was read
            return AdminRosterGuard.Conflict();
        }
        catch (DbUpdateException ex) when (!Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(ex))
        {
            return UsernameTaken(); // created by a concurrent request between the check and the insert
        }
        AppEvents.PersonCreated(AppEvents.Logger(http, AppEvents.PeopleCategory), user.Id, user.IsAdmin, AuthPrincipal.UserId(http.User));
        return Results.Created($"/api/users/{user.Id}", UserResponse.From(user, settings.Current, [], hasSecondFactor: false));
    }

    private static async Task<IResult> UpdateAsync(Guid id, UpdateUserRequest body, HttpContext http, AppDbContext db, PasswordHasher hasher, PasswordHashingGate gate,
        SignInSettingsService settings, FreshSignIn fresh, SecondFactorService factors, SessionStore sessions, CancellationToken ct)
    {
        // A change that could take an administrator away (judged from the body alone) holds the roster before any user
        // row its decision rests on is read, and its save then writes the roster revision it held (docs/SPEC.md 4.1d).
        var holds = AdminRosterGuard.Holds(body.IsAdmin, body.IsDisabled);
        // Setting a password, granting admin and re-enabling all add a way in: the acting admin must still be one when it
        // saves, so the roster is read (and checked unchanged at the save) before the acting user is read again.
        var addsAccess = body.Password is not null || body.IsAdmin == true || body.IsDisabled == false;
        if (holds) await AdminRosterGuard.HoldAsync(db, ct);
        else if (addsAccess) await AdminRosterGuard.CheckAsync(db, ct);
        if (addsAccess && await AdminRosterGuard.ActingAdminAsync(http, db, ct) is { } demoted) return demoted;

        var user = await db.Set<User>().SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return AuthEndpoints.Problem(StatusCodes.Status404NotFound, "Not found", "There is no such user.");

        var error = (body.DisplayName is null ? null : UsernameRules.ValidateDisplayName(body.DisplayName))
            ?? (body.Password is null ? null : UsernameRules.ValidateNewPassword(body.Password, user.Username, body.DisplayName ?? user.DisplayName));
        if (error is not null) return AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Check the details", error);

        // The last enabled admin cannot be demoted or disabled, or nobody could manage the instance.
        var wouldLoseAdmin = user.IsAdmin && !user.IsDisabled && (body.IsAdmin == false || body.IsDisabled == true);
        if (wouldLoseAdmin && !await db.Set<User>().AnyAsync(u => u.Id != id && u.IsAdmin && !u.IsDisabled, ct))
            return AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Last administrator",
                "There must always be at least one enabled administrator. Make someone else an administrator first.");

        // Adding a way in needs a fresh sign-in. Renaming, demoting and disabling only take away, and do not.
        // One's own password is one's own password from here too, so it asks what PATCH /auth/me does (docs/SPEC.md 4.45).
        var ownPassword = body.Password is not null && AuthPrincipal.UserId(http.User) == user.Id;
        if (addsAccess && await RequireFreshSignInAsync(http, db, settings, fresh, ownPassword ? FreshStrength.Both : FreshStrength.Fresh, body.CurrentPassword, ct) is { } refused)
            return refused;

        string? newHash = null;
        if (body.Password is not null)
        {
            var (ran, result) = await gate.TryRunAsync(() => hasher.Hash(body.Password), ct);
            if (!ran) return AuthEndpoints.Busy();
            newHash = result;
        }

        var (wasAdmin, wasDisabled) = (user.IsAdmin, user.IsDisabled);
        if (body.DisplayName is not null) user.DisplayName = body.DisplayName.Trim();

        // A new password or disabling the user ends every session the user already has. An admin setting their own
        // password keeps this browser's session: the ids of their other rows are read before the stamp save.
        var others = ownPassword ? await AuthEndpoints.OtherSessionIdsAsync(http, db, user.Id, ct) : null;
        if (newHash is not null)
        {
            user.ChangePassword(newHash);
        }
        if (body.IsDisabled == true && !user.IsDisabled) user.EndAllSessions();
        // Starting or ending a term as an enabled administrator moves the invite epoch, so no invite from an earlier term works.
        user.ChangeAdminStanding(body.IsAdmin, body.IsDisabled);

        // An invite is only as good as the admin who made it: someone who is no longer an enabled admin has every
        // invite they made deleted in this same save, so a link they kept is dead.
        try
        {
            if (!user.IsAdmin || user.IsDisabled) await InviteService.SaveRemovingInvitesOfAsync(db, user.Id, ct);
            else await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex) when (User.ClashedOnAUser(ex))
        {
            db.ChangeTracker.Clear(); // the person's password changed after this request read it
            return User.PasswordChangedMeanwhile("This person's password was changed while you were doing that. Nothing was saved; try again.");
        }
        catch (DbUpdateConcurrencyException) when (holds || addsAccess)
        {
            db.ChangeTracker.Clear(); // another change that could take an administrator away saved first
            return AdminRosterGuard.Conflict();
        }
        LogChanges(http, user, wasAdmin, wasDisabled);
        // An admin who set their own password stays signed in here; their other sessions have ended.
        if (others is not null) await AuthEndpoints.ReissueAsync(http, user, sessions, others);
        return Results.Ok(UserResponse.From(user, settings.Current, await BudgetGrants.OfUserAsync(db, user.Id, ct), await factors.IsOnAsync(user.Id, ct)));
    }

    /// <summary>One event for each change to a person's rights that this save made.</summary>
    private static void LogChanges(HttpContext http, User user, bool wasAdmin, bool wasDisabled)
    {
        var logger = AppEvents.Logger(http, AppEvents.PeopleCategory);
        var by = AuthPrincipal.UserId(http.User);
        if (user.IsAdmin && !wasAdmin) AppEvents.PersonMadeAdmin(logger, user.Id, by);
        if (!user.IsAdmin && wasAdmin) AppEvents.PersonNoLongerAdmin(logger, user.Id, by);
        if (user.IsDisabled && !wasDisabled) AppEvents.PersonDisabled(logger, user.Id, by);
        if (!user.IsDisabled && wasDisabled) AppEvents.PersonReEnabled(logger, user.Id, by);
    }

    /// <summary>The acting admin's fresh-sign-in proof, at the strength the caller names, as for a sensitive settings change. Null when it is good.</summary>
    internal static async Task<IResult?> RequireFreshSignInAsync(HttpContext http, AppDbContext db, SignInSettingsService settings, FreshSignIn fresh,
        FreshStrength strength, string? currentPassword, CancellationToken ct)
    {
        var acting = AuthPrincipal.UserId(http.User) is { } actingId ? await db.Set<User>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == actingId, ct) : null;
        if (acting is null) return Results.Unauthorized();
        return await fresh.RequireAsync(http, acting, settings.Current, strength, currentPassword, ct);
    }

    private static IResult UsernameTaken() =>
        AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Username in use", "That username is already in use.");
}
