using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Auth;

/// <summary>
/// An image an administrator uploaded, one row at most per <see cref="Key"/> (docs/SPEC.md 4.1c). Today the only key is
/// <see cref="OidcIconKey"/>, the single sign-on button's icon. <see cref="ContentType"/> comes from
/// <see cref="ImageKinds.Detect"/>, never from the request. The bytes are kept exactly as uploaded.
/// </summary>
public sealed class StoredImage
{
    public const string OidcIconKey = "oidc-icon";

    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Key { get; set; }
    public required string ContentType { get; set; }
    public required byte[] Bytes { get; set; }

    /// <summary>Lower-case hex of SHA-256 over <see cref="Bytes"/>.</summary>
    public required string Sha256 { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class StoredImageConfiguration : IEntityTypeConfiguration<StoredImage>
{
    public void Configure(EntityTypeBuilder<StoredImage> builder)
    {
        builder.ToTable("StoredImages");
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Key).HasMaxLength(100).IsRequired();
        builder.Property(i => i.ContentType).HasMaxLength(100).IsRequired();
        builder.Property(i => i.Bytes).IsRequired();
        builder.Property(i => i.Sha256).HasMaxLength(64).IsRequired();
        builder.HasIndex(i => i.Key).IsUnique();
    }
}
