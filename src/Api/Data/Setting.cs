using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Data;

/// <summary>
/// One instance-wide setting. Shared by every feature, so it lives with the context, not in a feature folder.
/// The key is unique, which also makes a row usable as a once-only guard (see <c>setup_complete</c>).
/// </summary>
public sealed class Setting
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Key { get; set; }
    public required string Value { get; set; }
}

public sealed class SettingConfiguration : IEntityTypeConfiguration<Setting>
{
    public void Configure(EntityTypeBuilder<Setting> builder)
    {
        builder.ToTable("Settings");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Key).HasMaxLength(100);
        // A concurrency token, so a save that read a value writes only while it is still stored: the single-sign-on
        // callback's save holds the settings version this way (Auth/SettingsVersionHold).
        builder.Property(s => s.Value).HasMaxLength(4000).IsConcurrencyToken();
        builder.HasIndex(s => s.Key).IsUnique();
    }
}

public static class SettingKeys
{
    public const string SetupComplete = "setup_complete";
}
