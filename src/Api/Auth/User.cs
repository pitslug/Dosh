using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Auth;

/// <summary>
/// A person who can sign in. A user has a password, an OIDC identity, or both.
/// An OIDC identity is the pair (issuer, subject) and nothing else: never the username or an email address.
/// </summary>
public sealed class User
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>As the person typed it. Set through <see cref="SetUsername"/> so the normalised copy stays in step.</summary>
    public string Username { get; private set; } = "";

    /// <summary>Upper-case copy of <see cref="Username"/>. Carries the unique index, which makes usernames case-insensitive on every database.</summary>
    public string NormalisedUsername { get; private set; } = "";

    public required string DisplayName { get; set; }

    /// <summary>
    /// An Argon2id string in PHC format (see <see cref="PasswordHasher"/>), or null for an OIDC-only user. Set directly only
    /// on a new user and by a sign-in's re-hash of the same password; a real change goes through <see cref="ChangePassword"/>.
    /// </summary>
    public string? PasswordHash { get; set; }

    /// <summary>
    /// Raised by every real password change (<see cref="ChangePassword"/>) and by nothing else: not a sign-in's re-hash. A
    /// concurrency token: every save of the row carries the value it was loaded with, so a write decided on an earlier read
    /// (a sign-in and its re-hash, another password change, a rename) never lands over a password changed since; it fails,
    /// and the endpoint answers <see cref="PasswordChangedMeanwhile"/>.
    /// </summary>
    public int PasswordRevision { get; private set; }

    /// <summary>A real change of password: the new hash, a new <see cref="PasswordRevision"/>, and every session ended.</summary>
    public void ChangePassword(string hash)
    {
        PasswordHash = hash;
        PasswordRevision++;
        EndAllSessions();
    }

    public string? OidcIssuer { get; set; }
    public string? OidcSubject { get; set; }
    public bool IsAdmin { get; set; }
    public bool IsDisabled { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// When the user's latest session was issued, in UTC: set by first-run set-up, a password sign-in, a single-sign-on
    /// sign-in and accepting an invite, and by nothing else (not a link, a re-authentication or a password change).
    /// </summary>
    public DateTimeOffset? LastSignedInAt { get; set; }

    /// <summary>
    /// The day the person last used the app, in the server's time zone (the container's <c>TZ</c>, <see cref="Scheduled.Clock.Today"/>).
    /// Written only by <see cref="LastUsed.WriteTodayAsync"/>, from cookie validation, once a day (requests that read the row before
    /// that write commits send an update that changes nothing): never by a save of the row, so it raises no concurrency token. Null until the first request on a session after this column was added.
    /// </summary>
    public DateOnly? LastUsedOn { get; private set; }

    /// <summary>
    /// Copied into every session when it is issued and compared on each request. Changing it ends all of the
    /// user's existing sessions; <see cref="EndAllSessions"/> is called when the password changes or the user is disabled.
    /// </summary>
    public string SessionStamp { get; private set; } = NewStamp();

    public void EndAllSessions() => SessionStamp = NewStamp();

    private static string NewStamp() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// The user's current term as an enabled administrator. Raised (by <see cref="ChangeAdminStanding"/>) whenever they stop
    /// or start being one. An invite records its creator's epoch when made or renewed and works only while they still match,
    /// so an invite that slipped past a demotion's clean-up never comes back to life when its creator is made an admin again.
    /// </summary>
    public int InviteEpoch { get; private set; }

    /// <summary>True while the user is an administrator and not disabled.</summary>
    public bool IsEnabledAdmin => IsAdmin && !IsDisabled;

    /// <summary>
    /// Applies a change to <see cref="IsAdmin"/> and <see cref="IsDisabled"/> (null leaves one as it is), raising
    /// <see cref="InviteEpoch"/> when it changes whether the user is an enabled administrator.
    /// </summary>
    public void ChangeAdminStanding(bool? isAdmin, bool? isDisabled)
    {
        var was = IsEnabledAdmin;
        if (isAdmin is { } admin) IsAdmin = admin;
        if (isDisabled is { } disabled) IsDisabled = disabled;
        if (IsEnabledAdmin != was) InviteEpoch++;
    }

    /// <summary>The 409 for a save refused because the person's password changed after it was read.</summary>
    public static IResult PasswordChangedMeanwhile(string detail) =>
        Results.Problem(title: "Password changed", detail: detail, statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["code"] = PasswordChangedCode });

    public const string PasswordChangedCode = "password_changed";

    /// <summary>True when a failed save failed on a user row, which only a password changed since it was read can do (<see cref="PasswordRevision"/>).</summary>
    public static bool ClashedOnAUser(DbUpdateConcurrencyException ex) => ex.Entries.Any(e => e.Entity is User);

    public void SetUsername(string username)
    {
        Username = username.Trim();
        NormalisedUsername = UsernameRules.Normalise(username);
    }
}

public sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("Users");
        builder.HasKey(u => u.Id);
        builder.Property(u => u.Username).HasMaxLength(UsernameRules.MaxLength).IsRequired();
        builder.Property(u => u.NormalisedUsername).HasMaxLength(UsernameRules.MaxLength).IsRequired();
        builder.Property(u => u.DisplayName).HasMaxLength(UsernameRules.MaxDisplayNameLength).IsRequired();
        builder.Property(u => u.PasswordHash).HasMaxLength(200);
        builder.Property(u => u.PasswordRevision).IsConcurrencyToken();
        builder.Property(u => u.OidcIssuer).HasMaxLength(500);
        builder.Property(u => u.OidcSubject).HasMaxLength(255);
        builder.Property(u => u.SessionStamp).HasMaxLength(64).IsRequired();
        builder.HasIndex(u => u.NormalisedUsername).IsUnique();
        // Both columns are null for password-only users; Postgres and sqlite treat nulls as distinct, so no filter is needed.
        builder.HasIndex(u => new { u.OidcIssuer, u.OidcSubject }).IsUnique();
    }
}
