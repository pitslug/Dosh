using System.Security.Cryptography;
using System.Text;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Auth;

/// <summary>
/// The way back in for an instance whose only admin signed in through a provider that is gone
/// (docs/SPEC.md 4.1a, Recovery). <c>AUTH_RESET_ADMIN_PASSWORD_FILE</c> names a file holding a username and a new
/// password on two lines. At start-up an existing user named there gets the password, is made an enabled admin
/// and is signed out everywhere, and password sign-in is on for that run. No user is ever created. A hash of the
/// file is stored so the same file is applied only once. The password is never logged. When
/// <c>AUTH_RESET_OUTCOME_FILE</c> is set, the outcome is also written there as one word (<see cref="Word"/>) for the
/// Windows app (docs/SPEC.md 4.34 "Reset password"); with recovery not set nothing is written.
/// Two-step sign-in is turned off for that user in the same save, on every kind of install (4.45): this is the way back in.
/// On the Windows app (<c>INSTALL_KIND=windows</c>), whose tray's Reset password uses this, it does that, sets the password and
/// signs that user out everywhere, and nothing else: no administrator rights, no turning a disabled user back on, and password
/// sign-in left as it is (owner, 21 December 2026). A server's recovery is unchanged.
/// </summary>
public sealed class RecoveryFile(IOptions<AuthSettings> environment, AppDbContext db, PasswordHasher hasher, PasswordHashingGate gate,
    SecondFactorService factors, About.InstallSettings install, ILogger<RecoveryFile> logger)
{
    /// <summary>
    /// <see cref="AppliedTurnedOff"/> and <see cref="AppliedPasswordOff"/>: the Windows app's reset set the password, but the
    /// user is turned off, or password sign-in is off, so they still cannot sign in with it (the tray says which).
    /// </summary>
    public enum Outcome { NotSet, Missing, AlreadyApplied, Invalid, UnknownUser, Applied, AppliedTurnedOff, AppliedPasswordOff }

    private const int MaxBytes = 4096;

    /// <summary>The word the outcome file holds for an outcome, or null for one that writes nothing.</summary>
    public static string? Word(Outcome outcome) => outcome switch
    {
        Outcome.Applied => "applied",
        Outcome.AppliedTurnedOff => "applied_turned_off",
        Outcome.AppliedPasswordOff => "applied_password_off",
        Outcome.UnknownUser => "unknown_user",
        Outcome.Invalid => "invalid",
        Outcome.Missing => "missing",
        Outcome.AlreadyApplied => "already_applied",
        _ => null,
    };

    /// <summary>The Windows app's Reset password: the password, and two-step sign-in off, alone (docs/SPEC.md 4.34).</summary>
    public bool PasswordOnly => install.Kind == About.InstallKind.Windows;

    public async Task<Outcome> ApplyAsync(CancellationToken ct = default)
    {
        var outcome = await ApplyFileAsync(ct);
        WriteOutcome(outcome);
        return outcome;
    }

    /// <summary>
    /// Writes the outcome's word, UTF-8 with no byte order mark and nothing after it, to a temporary file beside the
    /// outcome file and then moves it over, so a reader sees no file or the whole word. A failure is logged by type name
    /// and never stops start-up: the reset has already been decided.
    /// </summary>
    private void WriteOutcome(Outcome outcome)
    {
        var target = environment.Value.RecoveryOutcomeFile;
        if (target is null || Word(outcome) is not { } word) return;
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, word, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporary, target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Logging.AppEvents.RecoveryOutcomeNotWritten(logger, ex.GetType().Name);
            try { File.Delete(temporary); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
    }

    private async Task<Outcome> ApplyFileAsync(CancellationToken ct)
    {
        var path = environment.Value.RecoveryFile;
        if (path is null) return Outcome.NotSet;

        logger.LogWarning("{Setting} is set. Remove it once you can sign in again: the file is applied only once, and it holds a password.", AuthSettings.RecoveryFileKey);

        var file = new FileInfo(path);
        if (!file.Exists)
        {
            logger.LogWarning("The recovery file does not exist, so nothing was changed.");
            return Outcome.Missing;
        }
        if (file.Length > MaxBytes)
        {
            logger.LogError("The recovery file is too large to be a username and a password, so nothing was changed.");
            return Outcome.Invalid;
        }

        var bytes = await File.ReadAllBytesAsync(path, ct);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        if (await db.Set<Setting>().AnyAsync(s => s.Key == AuthSettingKeys.RecoveryFileHash && s.Value == hash, ct))
        {
            logger.LogInformation("The recovery file has already been applied, so nothing was changed.");
            return Outcome.AlreadyApplied;
        }

        var lines = Encoding.UTF8.GetString(bytes).Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var username = lines.Length > 0 ? lines[0].Trim() : "";
        var password = lines.Length > 1 ? lines[1] : "";
        // The length alone, not UsernameRules.ValidateNewPassword: this is the way back in when every other is lost (the tray's
        // Reset password uses it too), so it must not turn away a password for being an obvious one.
        if (username.Length == 0 || UsernameRules.ValidatePassword(password) is not null)
        {
            logger.LogError("The recovery file must hold a username on the first line and a new password of at least {Min} characters on the second, so nothing was changed.", UsernameRules.MinPasswordLength);
            return Outcome.Invalid;
        }

        var normalised = UsernameRules.Normalise(username);
        var user = await db.Set<User>().SingleOrDefaultAsync(u => u.NormalisedUsername == normalised, ct);
        if (user is null)
        {
            // The username is not logged: if the lines were swapped it would be the password.
            logger.LogError("The recovery file names no existing user. Nothing was changed and no user was created.");
            return Outcome.UnknownUser;
        }

        var (ran, newHash) = await gate.TryRunAsync(() => hasher.Hash(password), ct);
        if (!ran)
        {
            logger.LogError("The recovery file could not be applied because the server was busy. Restart to try again.");
            return Outcome.Invalid;
        }

        user.ChangePassword(newHash); // ends the user's sessions (User.EndAllSessions)
        var hadSecondFactor = await factors.StageOffAsync(db, user.Id, ct);
        await UpsertAsync(AuthSettingKeys.RecoveryFileHash, hash, ct);
        if (PasswordOnly)
        {
            var passwordRow = await db.Set<Setting>().Where(s => s.Key == AuthSettingKeys.PasswordEnabled).Select(s => s.Value).SingleOrDefaultAsync(ct);
            await db.SaveChangesAsync(ct);
            logger.LogWarning("The recovery file was applied: user {UserId} has a new password and was signed out everywhere. Their rights and password sign-in were left as they were.", user.Id);
            if (hadSecondFactor) Logging.AppEvents.SecondFactorOffByRecovery(logger, user.Id);
            // The tray's words must be true for the state this leaves: say when the password still cannot be used.
            if (user.IsDisabled) return Outcome.AppliedTurnedOff;
            return SignInSettingsService.PasswordSignInOn(environment.Value, passwordRow) ? Outcome.Applied : Outcome.AppliedPasswordOff;
        }

        user.ChangeAdminStanding(isAdmin: true, isDisabled: false); // a new term if they were not one: earlier invites stay dead
        // Also turn password sign-in on in the app's own settings, so the next start does not lock the admin out again.
        await UpsertAsync(AuthSettingKeys.PasswordEnabled, "true", ct);
        await db.SaveChangesAsync(ct);

        logger.LogWarning("The recovery file was applied: user {UserId} has a new password, is an enabled administrator and was signed out everywhere. Password sign-in is on for this run.", user.Id);
        if (hadSecondFactor) Logging.AppEvents.SecondFactorOffByRecovery(logger, user.Id);
        return Outcome.Applied;
    }

    private async Task UpsertAsync(string key, string value, CancellationToken ct)
    {
        var row = await db.Set<Setting>().SingleOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.Add(new Setting { Key = key, Value = value });
        else row.Value = value;
    }
}

/// <summary>
/// At start-up, after the database is ready and before requests are served: resolves the forwarded-headers options (so
/// a malformed <c>TRUSTED_PROXIES</c> stops start-up), applies the recovery file, loads the effective sign-in settings,
/// stops start-up if they leave no way to sign in, and registers the OIDC scheme if it is configured. Each refusal
/// writes a fixed Error event naming the setting before it throws, since an exception's message never reaches the log.
/// </summary>
public sealed class SignInStartup(IServiceScopeFactory scopes, SignInSettingsService settings, OidcSchemeManager schemes,
    IOptions<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions> forwarded, ILoggerFactory loggers) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var logger = loggers.CreateLogger(Logging.StartupSummary.Category);
        try
        {
            _ = forwarded.Value;
        }
        catch (TrustedProxiesException)
        {
            Logging.AppEvents.TrustedProxiesMalformed(logger);
            throw;
        }

        await using (var scope = scopes.CreateAsyncScope())
        {
            // Before any request: the settings version row every settings save and callback updates conditionally.
            try
            {
                await SettingsVersionHold.EnsureRowAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Logging.AppEvents.SettingsVersionSeedFailed(logger, ex.GetType().Name); // the type only, never the message
                throw;
            }
            var recovery = scope.ServiceProvider.GetRequiredService<RecoveryFile>();
            var outcome = await recovery.ApplyAsync(cancellationToken);
            // The Windows app's reset changes no sign-in setting, so it leaves this run's sign-in as it is too.
            if (outcome == RecoveryFile.Outcome.Applied && !recovery.PasswordOnly) settings.ForcePasswordSignInForThisRun();
        }
        var current = schemes.ReloadAndApply(settings);
        // Single sign-on counts when the issuer and client id are set, even if a stored secret cannot be read.
        if (!current.PasswordEnabled.Value && !current.OidcEnabled)
        {
            Logging.AppEvents.NoWayToSignIn(logger);
            throw new InvalidOperationException("No way to sign in: password sign-in is off and single sign-on is not set up.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
