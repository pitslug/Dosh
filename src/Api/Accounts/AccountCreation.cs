using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Accounts;

/// <summary>
/// An account to add. <see cref="AsAt"/> with <see cref="OpeningCents"/> is the opening figure: a tracking account's
/// first valuation, or a budget account's starting-balance row (none when the figure is zero). With no
/// <see cref="AsAt"/> there is neither, which only an import and a bank feed's link ask for: an import's starting balance arrives as an
/// imported row, and a link writes its own from the bank's balance (docs/SPEC.md 4.18 "Link").
/// A loan may come without <see cref="Loan"/> terms; the owner enters them later.
/// </summary>
public sealed record NewAccount(string? Name, AccountGroup Group, TrackingKind? TrackingKind)
{
    public string? ExternalId { get; init; }
    public DateOnly? AsAt { get; init; }
    public long OpeningCents { get; init; }
    public LoanInput? Loan { get; init; }

    /// <summary>The day a loan's first rate holds from, when there is no <see cref="AsAt"/>: a loan added with its bank feed (docs/SPEC.md 4.22).</summary>
    public DateOnly? RateFrom { get; init; }

    /// <summary>Only an import sets it: the source category the owner chose, kept as the payment category's <c>ExternalId</c>.</summary>
    public string? PaymentCategoryExternalId { get; init; }
}

/// <summary>
/// The one way an account is added and closed (SPEC 4.11, "Accounts"), shared by <see cref="AccountService"/> and the
/// importer: the sort order, the payment category of a card or loan, a loan's terms and repayment bill, and the rule
/// that an account closes only at zero. Changes the unit of work only; the caller saves.
/// </summary>
public static class AccountCreation
{
    public static async Task<Account> AddAsync(AppDbContext db, NewAccount spec, DateOnly today)
    {
        var name = RequireName(spec.Name);
        var trackingKind = RequireTrackingKind(spec.Group, spec.TrackingKind);
        if (spec.Group != AccountGroup.Loan && spec.Loan is not null) throw ApiProblem.BadInput("Only a loan account takes loan terms.");
        if (spec.Group == AccountGroup.Tracking && spec.AsAt is null) throw ApiProblem.BadInput("A tracking account needs its first valuation: asAt.");
        var rateFrom = spec.RateFrom ?? spec.AsAt;
        if (spec.Loan is not null && rateFrom is null) throw ApiProblem.BadInput("asAt is required: the date of the opening figure.");
        // A starting balance or a first valuation: bounded as every amount from outside is (AmountBounds).
        AmountBounds.Require(spec.OpeningCents, "The opening figure");
        var externalId = await RequireFreeExternalIdAsync(db, spec.ExternalId);

        var storedMax = await db.Set<Account>().MaxAsync(a => (int?)a.SortOrder) ?? -1;
        var localMax = db.Set<Account>().Local.Select(a => (int?)a.SortOrder).Max() ?? -1;
        var account = new Account
        {
            Name = name,
            Group = spec.Group,
            TrackingKind = trackingKind,
            ExternalId = externalId,
            SortOrder = Math.Max(storedMax, localMax) + 1,
        };
        db.Add(account);

        if (spec.PaymentCategoryExternalId is not null && PaymentCategories.KindFor(spec.Group) is null)
            throw new InvalidOperationException("Only a card or loan has a payment category.");
        if (PaymentCategories.KindFor(spec.Group) is not null) await PaymentCategories.CreateForAsync(db, account, spec.PaymentCategoryExternalId);

        if (spec.AsAt is DateOnly asAt)
        {
            if (spec.Group == AccountGroup.Tracking)
                db.Add(new Valuation { AccountId = account.Id, Date = asAt, AmountCents = spec.OpeningCents });
            else if (spec.OpeningCents != 0)
                AddStartingBalance(db, account, asAt, spec.OpeningCents, Timestamps.ToMicroseconds(DateTimeOffset.UtcNow));
        }

        if (spec.Loan is LoanInput loan)
        {
            var rate = RequireFirstRate(loan);
            var terms = new LoanTerms { AccountId = account.Id };
            var nextDue = await ApplyLoanTermsAsync(db, account, terms, loan, firstTerms: true);
            db.Add(terms);
            db.Add(new LoanRate { AccountId = account.Id, FromDate = rateFrom!.Value, RateBasisPoints = rate });
            await LoanRepaymentBill.SyncAsync(db, account, before: null, terms, nextDue, today);
        }

        return account;
    }

    /// <summary>
    /// A budget account's starting-balance row: cleared, no payee, no category. The bank feed's link writes one for an account
    /// that holds no transactions (docs/SPEC.md 4.18 "Link"). Changes the unit of work only.
    /// </summary>
    public static void AddStartingBalance(AppDbContext db, Account account, DateOnly date, long cents, DateTimeOffset createdAt) =>
        db.Add(new Transaction
        {
            AccountId = account.Id,
            Date = date,
            AmountCents = cents,
            State = TransactionState.Cleared,
            IsStartingBalance = true,
            CreatedAt = createdAt,
        });

    /// <summary>
    /// An account closes only at a zero balance; a tracking account's balance is a valuation, not money held, so it may
    /// close at any value (SPEC 4.8). A loan's bill goes inactive, and a card's or loan's payment category is hidden
    /// unless it holds money in any month from today's on. Closing a closed account does nothing. The balance and Available are read from
    /// the database, so the account's rows and the budget's allocations must be saved first.
    /// </summary>
    public static async Task CloseAsync(AppDbContext db, Account account, DateOnly today, MoneyAheadOnce money)
    {
        if (account.IsClosed) return;
        var totals = await AccountBalances.ForAccountAsync(db, account);
        if (account.Group != AccountGroup.Tracking && totals.BalanceCents != 0)
            throw ApiProblem.Conflict($"{account.Name} has a balance of {CentsText.Format(totals.BalanceCents)}. An account can only be closed at zero.");
        account.IsClosed = true;
        await LoanRepaymentBill.SetActiveAsync(db, account, false, today);
        await PaymentCategories.HideOnCloseAsync(db, account, money);
    }

    /// <summary>A new loan's rate: sent, and within its range.</summary>
    private static int RequireFirstRate(LoanInput loan) =>
        LoanRate.Check(loan.RateBasisPoints ?? throw ApiProblem.BadInput("loan.rateBasisPoints is required."));

    /// <summary>
    /// Every refusal of a new loan's terms, changing nothing: a loan added with its bank feed is judged before the bank is asked
    /// anything (docs/SPEC.md 4.22). <see cref="AddAsync"/> judges them again.
    /// </summary>
    internal static async Task CheckFirstTermsAsync(AppDbContext db, LoanInput loan)
    {
        RequireFirstRate(loan);
        await CheckLoanTermsAsync(db, accountId: null, loan, firstTerms: true);
    }

    /// <summary>
    /// Writes the terms (rate history aside) and answers the next-due date sent, range-checked, or null when none was sent.
    /// The terms hold no date: the date only builds or moves the repayment need (<see cref="LoanRepaymentBill.SyncAsync"/>).
    /// A loan's first terms need one (<paramref name="firstTerms"/>); later it is sent only to move the next repayment.
    /// </summary>
    internal static async Task<DateOnly?> ApplyLoanTermsAsync(AppDbContext db, Account account, LoanTerms terms, LoanInput loan, bool firstTerms)
    {
        (terms.RepaymentCents, terms.Frequency, var nextDue) = await CheckLoanTermsAsync(db, account.Id, loan, firstTerms);
        terms.OffsetAccountId = loan.OffsetAccountId;
        return nextDue;
    }

    /// <summary>The terms' refusals, and what they read as; <paramref name="accountId"/> is null for a loan not added yet.</summary>
    private static async Task<(long RepaymentCents, LoanFrequency Frequency, DateOnly? NextDue)> CheckLoanTermsAsync(AppDbContext db, Guid? accountId, LoanInput loan, bool firstTerms)
    {
        var repayment = loan.RepaymentCents ?? throw ApiProblem.BadInput("loan.repaymentCents is required.");
        if (repayment < 0) throw ApiProblem.BadInput("A repayment cannot be negative.");
        // It becomes the repayment need's amount, which the engine reads (AmountBounds).
        AmountBounds.Require(repayment, "The repayment");
        var frequency = loan.Frequency ?? throw ApiProblem.BadInput("loan.frequency is required: weekly, fortnightly or monthly.");
        if (firstTerms && loan.NextDue is null) throw ApiProblem.BadInput("loan.nextDue is required.");
        DateOnly? nextDue = loan.NextDue is DateOnly given ? DateBounds.Check(given, "loan.nextDue") : null;
        if (loan.OffsetAccountId is Guid offsetId)
        {
            var offset = await db.Set<Account>().FindAsync(offsetId) ?? throw ApiProblem.BadInput($"There is no account with id {offsetId}.");
            if (offset.Group != AccountGroup.Cash || offset.Id == accountId)
                throw ApiProblem.BadInput($"{offset.Name} cannot offset this loan; an offset must be a cash account.");
        }
        return (repayment, frequency, nextDue);
    }

    internal static TrackingKind? RequireTrackingKind(AccountGroup group, TrackingKind? kind) => group switch
    {
        AccountGroup.Tracking => kind ?? throw ApiProblem.BadInput("A tracking account needs a trackingKind: property, super, investment or other."),
        _ when kind is not null => throw ApiProblem.BadInput("Only a tracking account takes a trackingKind."),
        _ => null,
    };

    internal static string RequireName(string? name) =>
        FieldLimits.RequireName(name);

    /// <summary>An external id is unique within the budget; one already used, stored or added in this unit of work, is refused.</summary>
    private static async Task<string?> RequireFreeExternalIdAsync(AppDbContext db, string? externalId)
    {
        if (externalId is null) return null;
        if (string.IsNullOrWhiteSpace(externalId)) throw ApiProblem.BadInput("An external id cannot be blank.");
        FieldLimits.Check(externalId, FieldLimits.ExternalId, "externalId");
        if (db.Set<Account>().Local.Any(a => a.ExternalId == externalId) || await db.Set<Account>().AnyAsync(a => a.ExternalId == externalId))
            throw ApiProblem.Conflict("Another account in this budget already has that external id.");
        return externalId;
    }
}
