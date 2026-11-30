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

    /// <summary>An Argon2id string in PHC format (see <see cref="PasswordHasher"/>), or null for an OIDC-only user.</summary>
    public string? PasswordHash { get; set; }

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
    /// Copied into every session when it is issued and compared on each request. Changing it ends all of the
    /// user's existing sessions; <see cref="EndAllSessions"/> is called when the password changes or the user is disabled.
    /// </summary>
    public string SessionStamp { get; private set; } = NewStamp();

    public void EndAllSessions() => SessionStamp = NewStamp();

    private static string NewStamp() => Guid.NewGuid().ToString("N");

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
        builder.Property(u => u.OidcIssuer).HasMaxLength(500);
        builder.Property(u => u.OidcSubject).HasMaxLength(255);
        builder.Property(u => u.SessionStamp).HasMaxLength(64).IsRequired();
        builder.HasIndex(u => u.NormalisedUsername).IsUnique();
        // Both columns are null for password-only users; Postgres and sqlite treat nulls as distinct, so no filter is needed.
        builder.HasIndex(u => new { u.OidcIssuer, u.OidcSubject }).IsUnique();
    }
}
