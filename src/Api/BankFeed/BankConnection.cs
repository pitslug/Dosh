using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Budgeting.Api.BankFeed;

/// <summary>Where a connection stands (docs/SPEC.md 4.18 "When openfeed refuses"). Stored by word.</summary>
public enum BankConnectionState
{
    /// <summary>The code was exchanged but openfeed gave no disclosure grant yet: the person was sent to the consent address.</summary>
    AwaitingConsent,
    Working,
    /// <summary>The refresh was refused, or the client ID or DPoP key changed since the connection was made.</summary>
    ReconnectNeeded,
    /// <summary>403 <c>disclosure_grant_required</c>: the grant was revoked at openfeed.</summary>
    SharingStopped,
    /// <summary>402 <c>credit_exhausted</c>.</summary>
    CreditsOut,
}

/// <summary>
/// One person's openfeed disclosure grant in one budget (docs/SPEC.md 4.18 "Connections and links"). The refresh token is
/// kept only protected (<see cref="BankFeedTokens"/>): never logged, returned or put in an address. Access tokens are never
/// stored. <see cref="Revision"/> is a concurrency token raised by every write of the token or the state (never by the save
/// override), so two writers that read the same row cannot both save.
/// </summary>
public sealed class BankConnection : IBudgetOwned
{
    public const int MaxInstitutionsLength = 4000;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }

    /// <summary>The disclosure grant (a UUID, checked by <see cref="BankFeedIds.IsGrantId"/> before it is stored); null only while <see cref="BankConnectionState.AwaitingConsent"/>.</summary>
    public string? GrantId { get; set; }

    /// <summary>The client ID the connection was made with; a different current one makes it <see cref="BankConnectionState.ReconnectNeeded"/> when next used.</summary>
    public string ClientId { get; set; } = "";

    /// <summary>The DPoP key thumbprint (RFC 7638) its tokens are bound to; as <see cref="ClientId"/>.</summary>
    public string DpopThumbprint { get; set; } = "";

    /// <summary>The refresh token, protected by <see cref="BankFeedTokens"/> and stored base64url.</summary>
    public string RefreshTokenProtected { get; set; } = "";

    public BankConnectionState State { get; set; }
    public DateTimeOffset StateSince { get; set; }

    /// <summary>When temporary trouble began (empty 403, 429, 5xx, no answer); null while fine.</summary>
    public DateTimeOffset? TroubleSince { get; set; }

    /// <summary>The institution names the grant covers, one per line, for display only.</summary>
    public string Institutions { get; set; } = "";

    /// <summary>While <see cref="BankConnectionState.AwaitingConsent"/>: the one-time handle in the consent-return address.</summary>
    public string? ConsentHandle { get; set; }

    /// <summary>While <see cref="BankConnectionState.AwaitingConsent"/>: where the person returns after consent (the connect attempt's <c>returnTo</c>).</summary>
    public string? ConsentReturnTo { get; set; }

    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public int Revision { get; set; }

    /// <summary>Sets the state, and when it changes, when it began; raises <see cref="Revision"/>.</summary>
    public void SetState(BankConnectionState state, DateTimeOffset now)
    {
        if (State != state) StateSince = now;
        State = state;
        Revision++;
    }

    /// <summary>The institution names as a list (empty lines dropped).</summary>
    public IReadOnlyList<string> InstitutionList() =>
        Institutions.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

public sealed class BankConnectionConfiguration : IEntityTypeConfiguration<BankConnection>
{
    /// <summary>The one-grant-per-budget index, named so a clash on it can be told from any other.</summary>
    public const string GrantIndex = "IX_BankConnections_BudgetId_GrantId";

    public void Configure(EntityTypeBuilder<BankConnection> builder)
    {
        builder.ToTable("BankConnections");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.GrantId).HasMaxLength(36);
        builder.Property(c => c.ClientId).HasMaxLength(40).IsRequired();
        builder.Property(c => c.DpopThumbprint).HasMaxLength(64).IsRequired();
        builder.Property(c => c.RefreshTokenProtected).IsRequired();
        builder.Property(c => c.State).HasConversion(new StoredWordConverter<BankConnectionState>()).HasMaxLength(30);
        builder.Property(c => c.Institutions).HasMaxLength(BankConnection.MaxInstitutionsLength).IsRequired();
        builder.Property(c => c.ConsentHandle).HasMaxLength(64);
        builder.Property(c => c.ConsentReturnTo).HasMaxLength(BankFeedReturn.MaxLength);
        builder.Property(c => c.Revision).IsConcurrencyToken();
        // A grant is one connection per budget; a null grant (awaiting consent) is never equal to another on either database.
        builder.HasIndex(c => new { c.BudgetId, c.GrantId }, GrantIndex).IsUnique();
        builder.HasIndex(c => c.ConsentHandle).IsUnique();
    }
}
