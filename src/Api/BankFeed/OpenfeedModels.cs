namespace Budgeting.Api.BankFeed;

/// <summary>The endpoints from openfeed's discovery document, accepted only when its <c>issuer</c> is the configured one.</summary>
public sealed record OpenfeedDiscovery(string Issuer, Uri Par, Uri Authorize, Uri Token);

/// <summary>
/// What an openfeed call came to (docs/SPEC.md 4.18 "When openfeed refuses"). Every HTTP answer, and no answer at all, is
/// one of these: the client never throws for one.
/// </summary>
public enum OpenfeedOutcome
{
    /// <summary>Answered and read.</summary>
    Ok,

    /// <summary>401: the access or refresh token is no longer accepted (or the token endpoint refused the grant).</summary>
    Unauthorised,

    /// <summary>402 <c>credit_exhausted</c>: the developer's credits ran out; the consent stands.</summary>
    CreditsOut,

    /// <summary>403 <c>disclosure_grant_required</c>: the grant is absent or revoked; every call for it stops.</summary>
    GrantRevoked,

    /// <summary>A 403 on one account's own path that is not about the grant: that account is no longer shared.</summary>
    NotShared,

    /// <summary>403 <c>balance_unavailable</c>, or the data holder refusing a live balance: not a grant failure.</summary>
    BalanceUnavailable,

    /// <summary>An empty 403, 429, 5xx, no answer, an unreadable answer, or anything else: try again later.</summary>
    Transient,

    /// <summary>
    /// A collection past the client's bounds (pages, rows or one page's size): more history than one read brings. Asking
    /// again brings the same, so a person is asked for a later start date; a pull counts it as trouble.
    /// </summary>
    TooMuch,
}

/// <summary>An outcome and, only when it is <see cref="OpenfeedOutcome.Ok"/>, the value read.</summary>
public sealed record OpenfeedResult<T>(OpenfeedOutcome Outcome, T? Value)
{
    public static OpenfeedResult<T> Done(T value) => new(OpenfeedOutcome.Ok, value);

    public static OpenfeedResult<T> Refused(OpenfeedOutcome outcome) => new(outcome, default);
}

/// <summary>
/// A token answer. <see cref="GrantId"/> is <c>authorization_details[0].grant_id</c> as sent (null: no grant yet; an empty
/// value is null, as is an empty refresh token). Printing it (<c>ToString</c>, and so a result holding it) never shows
/// either token.
/// </summary>
public sealed record OpenfeedToken(string AccessToken, string? RefreshToken, string? GrantId)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("AccessToken = (redacted), RefreshToken = ").Append(RefreshToken is null ? "null" : "(redacted)")
            .Append(", GrantId = ").Append(GrantId ?? "null");
        return true;
    }
}

/// <summary>A bank account as listed (<c>BankingAccount</c>): <see cref="Name"/> is <c>displayName</c>, <see cref="Institution"/> <c>providerName</c>.</summary>
public sealed record OpenfeedAccount(string Id, string Name, string? MaskedNumber, string? Institution, string? Status, string? ProductCategory);

/// <summary>A live balance (<c>BankingBalance</c>), its amounts as the strings sent.</summary>
public sealed record OpenfeedBalance(string? Current, string? Available, string? Limit, string? Currency);

/// <summary>
/// What is taken of an account's detail (<c>BankingAccountDetail</c>, docs/SPEC.md 4.25): its lending rates and its loan's
/// instalment, all optional and as the strings sent. The answer's account number, BSB and everything else are read into nothing.
/// </summary>
public sealed record OpenfeedLoan(IReadOnlyList<OpenfeedLendingRate> Rates, string? MinInstalment, string? Currency, string? RepaymentFrequency,
    string? NextInstalmentDate);

/// <summary>One lending rate (<c>BankingLendingRate</c>): <see cref="Type"/> is <c>rateType</c>.</summary>
public sealed record OpenfeedLendingRate(string? Rate, string? Type);

/// <summary>
/// A bank transaction (<c>BankingTransaction</c>). Only <see cref="Id"/> and <see cref="AccountId"/> are guaranteed by openfeed;
/// either is empty when it was missing all the same. Amounts and dates are the strings sent.
/// </summary>
public sealed record OpenfeedTransaction(string Id, string AccountId, string? Amount, string? Currency, string? Status,
    string? PostedDateTime, string? ExecutionDateTime, string? ValueDateTime, string? TransactionDate,
    string? Description, string? Reference, string? MerchantName);
