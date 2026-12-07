using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.BankFeed;

/// <summary>Where one link stands (docs/SPEC.md 4.18 "When openfeed refuses"). Stored by word.</summary>
public enum BankLinkState
{
    Working,
    /// <summary>The account is no longer listed for the grant, or a 403 came on it alone.</summary>
    NoLongerShared,
    /// <summary>Temporary trouble has lasted 24 hours.</summary>
    NotUpdating,
}

/// <summary>
/// One bank account feeding one Dosh account (docs/SPEC.md 4.18 "Connections and links"). The bank's figures are kept for
/// display only: no balance, budget figure or engine input reads them. Made in the connections migration; only linking and
/// pulling write it. The counts of a pull are logged, never stored.
/// </summary>
public sealed class BankLink : IBudgetOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }

    /// <summary>The Dosh account fed (one link per account).</summary>
    public Guid AccountId { get; set; }

    public Guid ConnectionId { get; set; }

    /// <summary>The bank account id as openfeed listed it for the connection's grant (<see cref="BankFeedIds.IsBankAccountId"/>); unique within the connection.</summary>
    public string BankAccountId { get; set; } = "";

    public string BankAccountName { get; set; } = "";
    public string? MaskedNumber { get; set; }
    public string? Institution { get; set; }

    public DateOnly StartDate { get; set; }
    public BankLinkState State { get; set; }

    /// <summary>The newest posted date pulled.</summary>
    public DateOnly? NewestPostedDate { get; set; }

    /// <summary>When the last successful pull finished.</summary>
    public DateTimeOffset? LastPullAt { get; set; }

    public long? BankCurrentCents { get; set; }
    public long? BankAvailableCents { get; set; }
    public long? BankLimitCents { get; set; }
    public DateTimeOffset? BalanceReadAt { get; set; }
    public bool BalanceUnavailable { get; set; }

    public DateTimeOffset LinkedAt { get; set; }
}

public sealed class BankLinkConfiguration : IEntityTypeConfiguration<BankLink>
{
    public const int MaskedNumberLength = 50;

    /// <summary>One link per bank account in a budget, named so it does not replace the convention index on <c>BudgetId</c>.</summary>
    public const string BankAccountInBudgetIndex = "IX_BankLinks_BudgetId_BankAccountId";

    public void Configure(EntityTypeBuilder<BankLink> builder)
    {
        builder.ToTable("BankLinks");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.BankAccountId).HasMaxLength(BankFeedIds.MaxBankAccountIdLength).IsRequired();
        builder.Property(l => l.BankAccountName).HasMaxLength(200).IsRequired();
        builder.Property(l => l.MaskedNumber).HasMaxLength(MaskedNumberLength);
        builder.Property(l => l.Institution).HasMaxLength(200);
        builder.Property(l => l.State).HasConversion(new StoredWordConverter<BankLinkState>()).HasMaxLength(30);
        builder.HasIndex(l => l.AccountId).IsUnique();
        builder.HasIndex(l => new { l.ConnectionId, l.BankAccountId }).IsUnique();
        // Two connections listing the same bank account hold different locks, so only the database keeps it to one link.
        builder.HasIndex(l => new { l.BudgetId, l.BankAccountId }, BankAccountInBudgetIndex).IsUnique();
        builder.HasOne<Account>().WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<BankConnection>().WithMany().HasForeignKey(l => l.ConnectionId).OnDelete(DeleteBehavior.Restrict);
    }
}
