using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// One connect attempt (docs/SPEC.md 4.18 "Connect"). <see cref="Id"/> is the OAuth <c>state</c>: a one-time handle of 32
/// random bytes, base64url. It holds the person, where to return, the PKCE verifier and the nonce, never a token. It lasts
/// <see cref="Lifetime"/> and is deleted in the save that uses it; an older one is refused and removed.
/// </summary>
public sealed class BankFeedStart : IBudgetOwned
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public string Id { get; set; } = "";
    public Guid BudgetId { get; set; }
    public Guid UserId { get; set; }
    public string ReturnTo { get; set; } = "";
    public string CodeVerifier { get; set; } = "";
    public string Nonce { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }

    public bool ExpiredAt(DateTimeOffset now) => now - CreatedAt >= Lifetime || now < CreatedAt;
}

public sealed class BankFeedStartConfiguration : IEntityTypeConfiguration<BankFeedStart>
{
    public void Configure(EntityTypeBuilder<BankFeedStart> builder)
    {
        builder.ToTable("BankFeedStarts");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).HasMaxLength(64);
        builder.Property(s => s.ReturnTo).HasMaxLength(BankFeedReturn.MaxLength).IsRequired();
        builder.Property(s => s.CodeVerifier).HasMaxLength(128).IsRequired();
        builder.Property(s => s.Nonce).HasMaxLength(64).IsRequired();
    }
}
