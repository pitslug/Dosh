using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Auth;

/// <summary>
/// A person's two-step sign-in (docs/SPEC.md 4.45): the secret their authenticator app holds. Not budget data. Read and
/// written only by <see cref="SecondFactorService"/>.
/// </summary>
public sealed class SecondFactor
{
    public Guid UserId { get; set; }

    /// <summary>
    /// The secret, protected (<see cref="SecondFactorService.Purpose"/>). A concurrency token, so a Confirm that judged one
    /// secret never turns on another that a second Start put in its place.
    /// </summary>
    public required string Secret { get; set; }

    /// <summary>When Start gave the secret, in UTC, cut to whole microseconds.</summary>
    public DateTimeOffset StartedAt { get; set; }

    /// <summary>When it was turned on, or null while it is being set up: then nothing asks for a code.</summary>
    public DateTimeOffset? OnSince { get; set; }

    /// <summary>The step of the last code accepted. A concurrency token: of two requests with one code, one save fails.</summary>
    public long LastStep { get; set; }
}

/// <summary>One backup code not used yet (docs/SPEC.md 4.45). Using it deletes the row.</summary>
public sealed class BackupCode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }

    /// <summary>The code's SHA-256 (<see cref="BackupCodes.Hash"/>). The code itself is kept nowhere.</summary>
    public required string Hash { get; set; }
}

public sealed class SecondFactorConfiguration : IEntityTypeConfiguration<SecondFactor>
{
    public void Configure(EntityTypeBuilder<SecondFactor> builder)
    {
        builder.ToTable("SecondFactors");
        builder.HasKey(f => f.UserId);
        builder.Property(f => f.UserId).ValueGeneratedNever();
        builder.Property(f => f.Secret).IsRequired().IsConcurrencyToken();
        builder.Property(f => f.LastStep).IsConcurrencyToken();
        builder.HasOne<User>().WithOne().HasForeignKey<SecondFactor>(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class BackupCodeConfiguration : IEntityTypeConfiguration<BackupCode>
{
    public void Configure(EntityTypeBuilder<BackupCode> builder)
    {
        builder.ToTable("BackupCodes");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Hash).HasMaxLength(64).IsRequired();
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(c => c.UserId);
    }
}
