using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>The admin-only <c>/api/users</c> endpoints (docs/SPEC.md 4.1).</summary>
public static class UserEndpoints
{
    public sealed record UserResponse(Guid Id, string Username, string DisplayName, bool IsAdmin, bool IsDisabled, bool HasPassword, bool HasOidc)
    {
        /// <summary><c>hasOidc</c> is true only for a link under the current issuer: a link under an old issuer no longer lets anyone in.</summary>
        public static UserResponse From(User u, SignInSnapshot settings) => new(u.Id, u.Username, u.DisplayName, u.IsAdmin, u.IsDisabled, u.PasswordHash is not null, settings.HasCurrentLink(u));
    }

    public sealed record CreateUserRequest(string? Username, string? DisplayName, string? Password, bool IsAdmin);
    public sealed record UpdateUserRequest(string? DisplayName, bool? IsAdmin, bool? IsDisabled, string? Password);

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
        return users.Select(u => UserResponse.From(u, current)).ToList();
    }

    private static async Task<IResult> CreateAsync(CreateUserRequest body, AppDbContext db, PasswordHasher hasher, PasswordHashingGate gate, SignInSettingsService settings, CancellationToken ct)
    {
        var error = UsernameRules.ValidateUsername(body.Username)
            ?? UsernameRules.ValidateDisplayName(body.DisplayName)
            ?? (body.Password is null ? null : UsernameRules.ValidatePassword(body.Password));
        if (error is not null) return AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Check the details", error);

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
        catch (DbUpdateException)
        {
            return UsernameTaken(); // created by a concurrent request between the check and the insert
        }
        return Results.Created($"/api/users/{user.Id}", UserResponse.From(user, settings.Current));
    }

    private static async Task<IResult> UpdateAsync(Guid id, UpdateUserRequest body, AppDbContext db, PasswordHasher hasher, PasswordHashingGate gate, SignInSettingsService settings, CancellationToken ct)
    {
        var user = await db.Set<User>().SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return AuthEndpoints.Problem(StatusCodes.Status404NotFound, "Not found", "There is no such user.");

        var error = (body.DisplayName is null ? null : UsernameRules.ValidateDisplayName(body.DisplayName))
            ?? (body.Password is null ? null : UsernameRules.ValidatePassword(body.Password));
        if (error is not null) return AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Check the details", error);

        // The last enabled admin cannot be demoted or disabled, or nobody could manage the instance.
        var wouldLoseAdmin = user.IsAdmin && !user.IsDisabled && (body.IsAdmin == false || body.IsDisabled == true);
        if (wouldLoseAdmin && !await db.Set<User>().AnyAsync(u => u.Id != id && u.IsAdmin && !u.IsDisabled, ct))
            return AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Last administrator",
                "There must always be at least one enabled administrator. Make someone else an administrator first.");

        string? newHash = null;
        if (body.Password is not null)
        {
            var (ran, result) = await gate.TryRunAsync(() => hasher.Hash(body.Password), ct);
            if (!ran) return AuthEndpoints.Busy();
            newHash = result;
        }

        if (body.DisplayName is not null) user.DisplayName = body.DisplayName.Trim();
        if (body.IsAdmin is not null) user.IsAdmin = body.IsAdmin.Value;

        // A new password or disabling the user ends every session the user already has.
        if (newHash is not null)
        {
            user.PasswordHash = newHash;
            user.EndAllSessions();
        }
        if (body.IsDisabled == true && !user.IsDisabled) user.EndAllSessions();
        if (body.IsDisabled is not null) user.IsDisabled = body.IsDisabled.Value;
        await db.SaveChangesAsync(ct);
        return Results.Ok(UserResponse.From(user, settings.Current));
    }

    private static IResult UsernameTaken() =>
        AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Username in use", "That username is already in use.");
}
