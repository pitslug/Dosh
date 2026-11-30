using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.Auth;

/// <summary>
/// One signed-in session (docs/SPEC.md 4.1d). The cookie works only while this row exists, the user's session stamp
/// matches and the user is enabled; signing out deletes it. Not budget data. Rows are added only by
/// <c>SessionStore.Start</c>. <see cref="CreatedAt"/> is compared in memory only, never in SQL.
/// </summary>
public sealed class Session
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }

    /// <summary>When the session was started, in UTC, cut to whole microseconds.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class SessionConfiguration : IEntityTypeConfiguration<Session>
{
    public void Configure(EntityTypeBuilder<Session> builder)
    {
        builder.ToTable("Sessions");
        builder.HasKey(s => s.Id);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(s => s.UserId);
    }
}

/// <summary>
/// The one row that serialises changes which could take an enabled administrator away (docs/SPEC.md 4.1d). Its
/// <see cref="Revision"/> is raised only by <c>AdminRosterGuard.HoldAsync</c>; it is not <c>IRevisioned</c>.
/// </summary>
public sealed class AdminRoster
{
    public const int RowId = 1;

    public int Id { get; set; }
    public int Revision { get; set; }
}

public sealed class AdminRosterConfiguration : IEntityTypeConfiguration<AdminRoster>
{
    public void Configure(EntityTypeBuilder<AdminRoster> builder)
    {
        builder.ToTable("AdminRoster");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Revision).IsConcurrencyToken();
        builder.HasData(new AdminRoster { Id = AdminRoster.RowId, Revision = 0 });
    }
}
