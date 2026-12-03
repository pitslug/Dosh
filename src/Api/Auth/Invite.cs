using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Auth;

/// <summary>
/// An invitation to make an account (docs/SPEC.md 4.1b). It is not a user: no <see cref="User"/> row exists until
/// it is accepted, so an unaccepted invite can never sign in, hold a session or be linked. Only the SHA-256 hash of
/// the token is stored. <see cref="TokenHash"/> and <see cref="ExpiresAt"/> are concurrency tokens, so consuming,
/// renewing and cancelling an invite each fail (rather than act on a dead link) if another request changed it first.
/// </summary>
public sealed class Invite
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string DisplayName { get; set; }
    public bool IsAdmin { get; set; }

    /// <summary>Upper-case hex of SHA-256 over the token, from <see cref="InviteService.HashToken"/>.</summary>
    public required string TokenHash { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The administrator who made (or last renewed) the link. The invite is only as good as this user.</summary>
    public Guid CreatedByUserId { get; set; }

    /// <summary>
    /// The creator's <see cref="User.InviteEpoch"/> when they made or last renewed the link. The invite is usable only
    /// while it still equals the creator's, so one made in the instant of a demotion stays dead after a re-promotion.
    /// </summary>
    public int CreatorEpoch { get; set; }
}

public sealed class InviteConfiguration : IEntityTypeConfiguration<Invite>
{
    public void Configure(EntityTypeBuilder<Invite> builder)
    {
        builder.ToTable("Invites");
        builder.HasKey(i => i.Id);
        builder.Property(i => i.DisplayName).HasMaxLength(UsernameRules.MaxDisplayNameLength).IsRequired();
        builder.Property(i => i.TokenHash).HasMaxLength(64).IsRequired().IsConcurrencyToken();
        builder.Property(i => i.ExpiresAt).IsConcurrencyToken();
        builder.HasIndex(i => i.TokenHash).IsUnique();
        builder.HasIndex(i => i.CreatedByUserId);
        builder.HasOne<User>().WithMany().HasForeignKey(i => i.CreatedByUserId).OnDelete(DeleteBehavior.Cascade);
    }
}
