using Budgeting.Api.Budget;
using Budgeting.Api.Budgets;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Auth;

/// <summary>The answers about a code (docs/SPEC.md 4.45). The codes and the words are part of the API contract.</summary>
internal static class SecondFactorProblem
{
    public const string NeededCode = "second_factor_needed";
    public const string WrongCode = "second_factor_wrong";
    public const string TriesCode = "second_factor_tries";
    public const string UnreadableCode = "second_factor_unreadable";
    public const string OnCode = "second_factor_on";
    public const string OffCode = "second_factor_off";
    public const string UnavailableCode = "second_factor_unavailable";
    public const string KeysNotKeptCode = "second_factor_keys_not_kept";
    public const string StartAgainCode = "second_factor_start_again";

    public const string WrongWords = "That code is not right. Codes change every 30 seconds and work once.";
    public const string UnreadableWords =
        "Codes from your authenticator app cannot be checked: this server has lost the key that protects them. Use a backup code, or ask an administrator to turn two-step sign-in off.";

    public static IResult Needed() => Of(StatusCodes.Status401Unauthorized, "Code needed", NeededCode,
        "Enter the code from your authenticator app. If this app has no box for it, update the app.");

    public static IResult Wrong(int status) => Of(status, "Code not right", WrongCode, WrongWords);

    public static IResult Unreadable() => Of(StatusCodes.Status401Unauthorized, "Codes cannot be checked", UnreadableCode, UnreadableWords);

    /// <summary><paramref name="freshSignIn"/>: at a fresh sign-in, what it asked for, as its 403s carry, so the client keeps those boxes open.</summary>
    public static IResult Tries(string? freshSignIn = null) => Of(StatusCodes.Status429TooManyRequests, "Too many attempts", TriesCode,
        freshSignIn == FreshSignIn.NeedsCode // whoever sent them needed a signed-in browser, and no password
            ? "Too many wrong codes. Use a backup code, or try again later. If you did not enter them, someone may be using your account: sign out everywhere and change your password."
            : "Too many wrong codes. Use a backup code, or try again later. If you did not enter them, someone knows your password: change it.",
        freshSignIn);

    /// <summary>Too many wrong codes while setting it up: there is no backup code yet, and the person is signed in.</summary>
    public static IResult SetUpTries() => Of(StatusCodes.Status429TooManyRequests, "Too many attempts", TriesCode, "Too many wrong codes. Wait a few minutes and try again.");

    public static IResult AlreadyOn() => Of(StatusCodes.Status409Conflict, "Not allowed", OnCode, "Two-step sign-in is already on.");

    public static IResult Off() => Of(StatusCodes.Status409Conflict, "Not allowed", OffCode, "Two-step sign-in is off.");

    public static IResult Unavailable() => Of(StatusCodes.Status409Conflict, "Not allowed", UnavailableCode, "Two-step sign-in is for people who sign in with a password.");

    public static IResult KeysNotKept() => Of(StatusCodes.Status409Conflict, "Not allowed", KeysNotKeptCode,
        "Two-step sign-in cannot be turned on until the server keeps its signing keys. Set DATA_DIR to a kept volume first.");

    public static IResult StartAgain() => Of(StatusCodes.Status409Conflict, "Start again", StartAgainCode, "That set-up has run out. Start again and scan the new picture.");

    private static IResult Of(int status, string title, string code, string detail, string? freshSignIn = null)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (freshSignIn is not null) extensions["freshSignIn"] = freshSignIn;
        return Results.Problem(title: title, detail: detail, statusCode: status, extensions: extensions);
    }
}

/// <summary>
/// Turning two-step sign-in on and off (docs/SPEC.md 4.45): <c>/auth/me/second-factor</c> for the signed-in person, and an
/// administrator's off for someone else. The secret and the backup codes are in the answers that make them and nowhere else.
/// </summary>
public static class SecondFactorEndpoints
{
    /// <summary>Lost races before an off gives up. Each lost one is a code spent, or a new set of codes, since it read them.</summary>
    private const int OffTries = 5;

    /// <summary><c>state</c> is <c>on</c>, <c>off</c> or <c>unavailable</c> (password sign-in is off, or the person has no password).</summary>
    public sealed record StateResponse(string State, int BackupCodesLeft);

    /// <summary><c>currentPassword</c> is the fresh-sign-in proof, as elsewhere.</summary>
    public sealed record ProofRequest(string? CurrentPassword)
    {
        public override string ToString() => nameof(ProofRequest);
    }

    public sealed record StartResponse(string Secret, string Uri)
    {
        /// <summary>Never the secret.</summary>
        public override string ToString() => nameof(StartResponse);
    }

    public sealed record ConfirmRequest(string? Code)
    {
        /// <summary>Never the code.</summary>
        public override string ToString() => nameof(ConfirmRequest);
    }

    public sealed record BackupCodesResponse(IReadOnlyList<string> BackupCodes)
    {
        /// <summary>Never the codes.</summary>
        public override string ToString() => nameof(BackupCodesResponse);
    }

    public static void Map(IEndpointRouteBuilder api)
    {
        var mine = api.MapGroup("/auth/me/second-factor").AddEndpointFilter<ApiErrorFilter>();
        mine.MapGet("", StateAsync);
        mine.MapPost("/start", StartAsync);
        mine.MapPost("/confirm", ConfirmAsync);
        mine.MapPost("/backup-codes", NewBackupCodesAsync);
        mine.MapPost("/off", OffAsync);
        api.MapPost("/users/{id:guid}/second-factor/off", OffForAsync).RequireAuthorization(AuthNames.AdminPolicy).AddEndpointFilter<ApiErrorFilter>();
    }

    private static async Task<User?> SignedInAsync(HttpContext http, AppDbContext db, CancellationToken ct) =>
        AuthPrincipal.UserId(http.User) is { } id ? await db.Set<User>().SingleOrDefaultAsync(u => u.Id == id, ct) : null;

    private static bool IsAvailable(User user, SignInSettingsService settings) => settings.Current.PasswordEnabled.Value && user.PasswordHash is not null;

    private static async Task<IResult> StateAsync(HttpContext http, AppDbContext db, SignInSettingsService settings, SecondFactorService factors, CancellationToken ct)
    {
        if (await SignedInAsync(http, db, ct) is not { } user) return Results.Unauthorized();
        if (!IsAvailable(user, settings)) return Results.Ok(new StateResponse("unavailable", 0));
        return Results.Ok(await factors.IsOnAsync(user.Id, ct)
            ? new StateResponse("on", await SecondFactorService.BackupCodesLeftAsync(db, user.Id, ct))
            : new StateResponse("off", 0));
    }

    /// <summary>Gives a new secret to scan, in place of one not confirmed yet. Nothing asks for a code until Confirm.</summary>
    private static async Task<IResult> StartAsync(ProofRequest? body, HttpContext http, AppDbContext db, SignInSettingsService settings, FreshSignIn fresh,
        SecondFactorService factors, KeyStorageStatus storage, IOptions<AuthSettings> environment, CancellationToken ct)
    {
        if (await SignedInAsync(http, db, ct) is not { } user) return Results.Unauthorized();
        if (!IsAvailable(user, settings)) return SecondFactorProblem.Unavailable();
        if (await factors.IsOnAsync(user.Id, ct)) return SecondFactorProblem.AlreadyOn();
        // A secret protected by keys that are not kept could not be read after a restart.
        if (!storage.KeysInDataDir) return SecondFactorProblem.KeysNotKept();
        if (await fresh.RequireAsync(http, user, settings.Current, FreshStrength.Fresh, body?.CurrentPassword, ct) is { } refused) return refused;

        if (await factors.StageStartAsync(db, user.Id, ct) is not { } secret) return SecondFactorProblem.AlreadyOn();
        await db.SaveChangesAsync(ct); // another Start or a Confirm that saved first is a clash (ApiErrorFilter)
        return Results.Ok(new StartResponse(secret, Totp.Uri(environment.Value.AppName, user.Username, secret)));
    }

    /// <summary>
    /// Turns it on with the first code: the ten backup codes are in this answer and never again. As a new password does, it ends
    /// the person's other sessions and re-issues this one.
    /// </summary>
    private static async Task<IResult> ConfirmAsync(ConfirmRequest? body, HttpContext http, AppDbContext db, SignInSettingsService settings,
        SecondFactorService factors, SessionStore sessions, CancellationToken ct)
    {
        if (await SignedInAsync(http, db, ct) is not { } user) return Results.Unauthorized();
        if (!IsAvailable(user, settings)) return SecondFactorProblem.Unavailable();
        var address = ClientAddress.Of(http);
        var (outcome, codes) = await factors.ConfirmAsync(db, user.Id, body?.Code, address, ct);
        switch (outcome)
        {
            case ConfirmOutcome.Right: break;
            case ConfirmOutcome.AlreadyOn: return SecondFactorProblem.AlreadyOn();
            case ConfirmOutcome.StartAgain: return SecondFactorProblem.StartAgain();
            case ConfirmOutcome.TooMany: return SecondFactorProblem.SetUpTries();
            default: return SecondFactorProblem.Wrong(StatusCodes.Status400BadRequest); // 401 would say the person is signed out
        }

        var others = await AuthEndpoints.OtherSessionIdsAsync(http, db, user.Id, ct); // read before the stamp save
        user.EndAllSessions();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex) when (User.ClashedOnAUser(ex))
        {
            db.ChangeTracker.Clear();
            return User.PasswordChangedMeanwhile("Your password was changed by another request while this was being saved. Nothing was saved.");
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another Confirm turned it on first, or another Start put a new secret in place of the one this code was judged against.
            db.ChangeTracker.Clear();
            return await factors.IsOnAsync(user.Id, ct) ? SecondFactorProblem.AlreadyOn() : SecondFactorProblem.StartAgain();
        }
        AppEvents.SecondFactorOn(AppEvents.Logger(http, AppEvents.SignInCategory), user.Id, address);
        await AuthEndpoints.ReissueAsync(http, user, sessions, others);
        return Results.Ok(new BackupCodesResponse(codes));
    }

    /// <summary>
    /// Ten new backup codes, in this answer and never again. Every old one stops working. They stand in for the authenticator
    /// app, so they ask for what turning it off asks for.
    /// </summary>
    private static async Task<IResult> NewBackupCodesAsync(ProofRequest? body, HttpContext http, AppDbContext db, SignInSettingsService settings, FreshSignIn fresh,
        SecondFactorService factors, CancellationToken ct)
    {
        if (await SignedInAsync(http, db, ct) is not { } user) return Results.Unauthorized();
        if (!IsAvailable(user, settings)) return SecondFactorProblem.Unavailable();
        if (!await factors.IsOnAsync(user.Id, ct)) return SecondFactorProblem.Off();
        if (await fresh.RequireAsync(http, user, settings.Current, FreshStrength.Both, body?.CurrentPassword, ct) is { } refused) return refused;

        // Serialisable, so of two at once one set is left: with no old rows to clash on, plain saves would leave twenty codes.
        var codes = await Serialisable.RunAsync(db, async () =>
        {
            var made = await factors.StageNewCodesAsync(db, user.Id, ct);
            if (made is not null) await db.SaveChangesAsync(ct);
            return made;
        }, isClash: e => e is DbUpdateConcurrencyException || BudgetService.IsSerialisationClash(e), retryOnce: true, ct: ct);
        return codes is null ? SecondFactorProblem.Off() : Results.Ok(new BackupCodesResponse(codes));
    }

    /// <summary>Turns it off for the signed-in person. Off already, it does nothing and asks for nothing.</summary>
    private static async Task<IResult> OffAsync(ProofRequest? body, HttpContext http, AppDbContext db, SignInSettingsService settings, FreshSignIn fresh,
        SecondFactorService factors, SessionStore sessions, CancellationToken ct)
    {
        if (await SignedInAsync(http, db, ct) is not { } user) return Results.Unauthorized();
        if (!await factors.IsOnAsync(user.Id, ct)) return Results.NoContent();
        if (await fresh.RequireAsync(http, user, settings.Current, FreshStrength.Both, body?.CurrentPassword, ct) is { } refused) return refused;

        for (var attempt = 1; ; attempt++)
        {
            if (!await factors.StageOffAsync(db, user.Id, ct)) return Results.NoContent(); // another request turned it off first
            var others = await AuthEndpoints.OtherSessionIdsAsync(http, db, user.Id, ct); // read before the stamp save
            user.EndAllSessions();
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException ex) when (User.ClashedOnAUser(ex))
            {
                db.ChangeTracker.Clear();
                return User.PasswordChangedMeanwhile("Your password was changed by another request while this was being saved. Nothing was saved.");
            }
            catch (DbUpdateConcurrencyException) when (attempt < OffTries)
            {
                // A code was spent, or new backup codes made, since the rows were read. This takes them all away, so read again.
                db.ChangeTracker.Clear();
                if (await SignedInAsync(http, db, ct) is not { } again) return Results.Unauthorized();
                user = again;
                continue;
            }
            AppEvents.SecondFactorOff(AppEvents.Logger(http, AppEvents.SignInCategory), user.Id, ClientAddress.Of(http));
            await AuthEndpoints.ReissueAsync(http, user, sessions, others);
            return Results.NoContent();
        }
    }

    /// <summary>
    /// An administrator turns it off for someone else, who has lost their phone. It takes a lock off another person's account, so
    /// it is guarded as granting rights is: the roster, the acting administrator read again after it, and a fresh sign-in. It
    /// ends that person's sessions, never the administrator's own.
    /// </summary>
    private static async Task<IResult> OffForAsync(Guid id, ProofRequest? body, HttpContext http, AppDbContext db, SignInSettingsService settings, FreshSignIn fresh,
        SecondFactorService factors, SessionStore sessions, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            await AdminRosterGuard.CheckAsync(db, ct);
            if (await AdminRosterGuard.ActingAdminAsync(http, db, ct) is { } demoted) return demoted;
            var user = await db.Set<User>().SingleOrDefaultAsync(u => u.Id == id, ct);
            if (user is null) return AuthEndpoints.Problem(StatusCodes.Status404NotFound, "Not found", "There is no such user.");
            var by = AuthPrincipal.UserId(http.User);
            if (by == id) return AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Not allowed", "Turn yours off in your own settings.");
            var on = await factors.IsOnAsync(id, ct);
            if (on && attempt == 1
                && await UserEndpoints.RequireFreshSignInAsync(http, db, settings, fresh, FreshStrength.Fresh, body?.CurrentPassword, ct) is { } refused) return refused;
            if (on && await factors.StageOffAsync(db, id, ct))
            {
                var theirs = await SessionStore.IdsOfAsync(db, id, except: null, ct); // read before the stamp save
                user.EndAllSessions();
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException ex) when (User.ClashedOnAUser(ex))
                {
                    db.ChangeTracker.Clear();
                    return User.PasswordChangedMeanwhile("This person's password was changed while you were doing that. Nothing was saved; try again.");
                }
                catch (DbUpdateConcurrencyException ex) when (ex.Entries.Any(e => e.Entity is AdminRoster))
                {
                    db.ChangeTracker.Clear();
                    return AdminRosterGuard.Conflict();
                }
                catch (DbUpdateConcurrencyException) when (attempt < OffTries)
                {
                    db.ChangeTracker.Clear(); // a code was spent since the rows were read: read everything again, the roster included
                    continue;
                }
                AppEvents.SecondFactorOffByAdmin(AppEvents.Logger(http, AppEvents.SignInCategory), id, by, ClientAddress.Of(http));
                await sessions.RemoveAsync(theirs);
            }
            return Results.Ok(UserEndpoints.UserResponse.From(user, settings.Current, await BudgetGrants.OfUserAsync(db, id, ct), hasSecondFactor: false));
        }
    }
}
