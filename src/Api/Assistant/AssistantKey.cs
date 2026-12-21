using System.Security.Cryptography;
using System.Text;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using BudgetRow = Budgeting.Api.Budgets.Budget;

namespace Budgeting.Api.Assistant;

/// <summary>
/// The one key that lets an AI assistant read a budget (docs/SPEC.md 4.40). It belongs to the instance, not to the budget's
/// data, because it is looked up before any budget is set; deleting the budget takes it by cascade. Only the SHA-256 hash of
/// the key is stored. <see cref="KeyId"/>, <see cref="IncludePayees"/> and <see cref="MayChange"/> are concurrency tokens, so two changes made from the
/// same read never both land.
/// </summary>
public sealed class AssistantKey
{
    public Guid BudgetId { get; set; }

    /// <summary>New each time a key is made: what a page says it was shown, so a stale page changes nothing.</summary>
    public Guid KeyId { get; set; }

    /// <summary>Upper-case hex of SHA-256 over the key, from <see cref="AssistantKeyText.Hash"/>.</summary>
    public required string KeyHash { get; set; }

    /// <summary>Whether the assistant may read payees, notes and the names of pays.</summary>
    public bool IncludePayees { get; set; }

    /// <summary>
    /// Whether the assistant may categorise and approve what is waiting (docs/SPEC.md 4.42). Needs <see cref="IncludePayees"/>:
    /// turning payees off turns this off in the same save.
    /// </summary>
    public bool MayChange { get; set; }

    /// <summary>The administrator who made the key. The key is only as good as this user.</summary>
    public Guid CreatedByUserId { get; set; }

    /// <summary>The maker's <see cref="User.InviteEpoch"/> when they made it; the key works only while the two are equal.</summary>
    public int CreatorEpoch { get; set; }

    public DateOnly MadeOn { get; set; }

    /// <summary>The last day the key was used, or null. Written only by <see cref="LastUsed.WriteAssistantTodayAsync"/>.</summary>
    public DateOnly? LastUsedOn { get; set; }
}

public sealed class AssistantKeyConfiguration : IEntityTypeConfiguration<AssistantKey>
{
    public void Configure(EntityTypeBuilder<AssistantKey> builder)
    {
        builder.ToTable("AssistantKeys");
        builder.HasKey(k => k.BudgetId);
        builder.Property(k => k.BudgetId).ValueGeneratedNever();
        builder.Property(k => k.KeyId).IsConcurrencyToken();
        builder.Property(k => k.IncludePayees).IsConcurrencyToken();
        builder.Property(k => k.MayChange).IsConcurrencyToken();
        builder.Property(k => k.KeyHash).HasMaxLength(64).IsRequired();
        builder.HasIndex(k => k.KeyHash).IsUnique();
        builder.HasIndex(k => k.CreatedByUserId);
        builder.HasOne<BudgetRow>().WithOne().HasForeignKey<AssistantKey>(k => k.BudgetId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(k => k.CreatedByUserId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>The key as text: how it is made, the one shape it has, and its hash.</summary>
public static class AssistantKeyText
{
    public const string Prefix = "assistant_";
    private const int RandomBytes = 32;
    private const int RandomLength = 43; // 32 bytes as unpadded base64url

    private static readonly System.Buffers.SearchValues<char> Letters =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_");

    public static string New() => Prefix + System.Buffers.Text.Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(RandomBytes));

    /// <summary>Whether the text has a key's exact shape, so anything else is refused before it is hashed or looked up.</summary>
    public static bool HasShape(string text) =>
        text.Length == Prefix.Length + RandomLength && text.StartsWith(Prefix, StringComparison.Ordinal)
        && text.AsSpan(Prefix.Length).IndexOfAnyExcept(Letters) < 0;

    public static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(key)));
}

/// <summary>
/// The one rule for whether a stored key works (docs/SPEC.md 4.40): its maker is an enabled administrator in the term they
/// made it in (<see cref="User.InviteEpoch"/>), as an invite's creator must be. A row that fails it is read as no key.
/// </summary>
public static class AssistantKeys
{
    /// <summary>A key that works, with its maker's name.</summary>
    public sealed record Working(AssistantKey Key, string MadeBy);

    public static Task<Working?> OfBudgetAsync(AppDbContext db, Guid budgetId, CancellationToken ct) =>
        FirstAsync(db, db.Set<AssistantKey>().AsNoTracking().Where(k => k.BudgetId == budgetId), ct);

    public static Task<Working?> ByHashAsync(AppDbContext db, string hash, CancellationToken ct) =>
        FirstAsync(db, db.Set<AssistantKey>().AsNoTracking().Where(k => k.KeyHash == hash), ct);

    private static async Task<Working?> FirstAsync(AppDbContext db, IQueryable<AssistantKey> keys, CancellationToken ct)
    {
        var found = await (from k in keys
                           join u in db.Set<User>().AsNoTracking() on k.CreatedByUserId equals u.Id
                           where u.IsAdmin && !u.IsDisabled && u.InviteEpoch == k.CreatorEpoch
                           select new { Key = k, u.DisplayName }).SingleOrDefaultAsync(ct);
        return found is null ? null : new Working(found.Key, found.DisplayName);
    }
}
