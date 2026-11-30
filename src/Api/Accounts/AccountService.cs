using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Accounts;

/// <summary>Adds, edits, closes and lists accounts.</summary>
public sealed class AccountService(AppDbContext db, TimeProvider time)
{
    public async Task<List<AccountView>> ListAsync()
    {
        var accounts = await db.Set<Account>().ToListAsync();
        var views = await ViewsAsync(accounts);
        return accounts
            .OrderBy(a => a.SortOrder).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Select(a => views[a.Id])
            .ToList();
    }

    public async Task<AccountView> GetAsync(Guid id) => (await ViewsAsync([await FindAsync(id)])).Values.Single();

    /// <summary>
    /// Adds an account with its opening figure: a starting transaction for a budget account (skipped when the
    /// figure is zero) or the first valuation for a tracking account. A card or loan also gets its payment
    /// category, and a loan its terms, its first rate and its repayment as a bill on that category.
    /// </summary>
    public async Task<Guid> CreateAsync(CreateAccountInput input)
    {
        var name = RequireName(input.Name);
        var group = input.Group ?? throw ApiProblem.BadInput("group is required: cash, credit, loan or tracking.");
        var asAt = DateBounds.Check(input.AsAt ?? throw ApiProblem.BadInput("asAt is required: the date of the opening figure."), "asAt");
        var opening = input.OpeningCents ?? 0;
        var trackingKind = RequireTrackingKind(group, input.TrackingKind);
        if (group == AccountGroup.Loan && input.Loan is null)
            throw ApiProblem.BadInput("A loan needs its terms: rateBasisPoints, repaymentCents, frequency and nextDue.");
        if (group != AccountGroup.Loan && input.Loan is not null) throw ApiProblem.BadInput("Only a loan account takes loan terms.");

        var account = new Account
        {
            Name = name,
            Group = group,
            TrackingKind = trackingKind,
            SortOrder = (await db.Set<Account>().MaxAsync(a => (int?)a.SortOrder) ?? -1) + 1,
        };
        db.Add(account);

        if (PaymentCategories.KindFor(group) is not null) await PaymentCategories.CreateForAsync(db, account);

        if (group == AccountGroup.Tracking)
            db.Add(new Valuation { AccountId = account.Id, Date = asAt, AmountCents = opening });
        else if (opening != 0)
            db.Add(new Transaction
            {
                AccountId = account.Id,
                Date = asAt,
                AmountCents = opening,
                State = TransactionState.Cleared,
                IsStartingBalance = true,
                CreatedAt = DateTimeOffset.UtcNow,
            });

        if (input.Loan is LoanInput loan)
        {
            var rate = loan.RateBasisPoints ?? throw ApiProblem.BadInput("loan.rateBasisPoints is required.");
            if (rate < 0) throw ApiProblem.BadInput("A loan rate cannot be negative.");
            var terms = new LoanTerms { AccountId = account.Id };
            await ApplyLoanTermsAsync(account, terms, loan);
            db.Add(terms);
            db.Add(new LoanRate { AccountId = account.Id, FromDate = asAt, RateBasisPoints = rate });
            await LoanRepaymentBill.SyncAsync(db, account, before: null, terms, Today());
        }

        await db.SaveChangesAsync();
        return account.Id;
    }

    public async Task UpdateAsync(Guid id, UpdateAccountInput input)
    {
        var account = await FindAsync(id);

        if (input.Name is not null)
        {
            var oldName = account.Name;
            account.Name = RequireName(input.Name);
            if (account.PaymentCategoryId is Guid paymentId && await db.Set<Category>().FindAsync(paymentId) is Category payment)
            {
                payment.Name = account.Name;
                // The loan's repayment bill keeps the account's name unless the owner renamed it.
                if (account.Group == AccountGroup.Loan && await LoanRepaymentBill.FindAsync(db, paymentId) is { } named && named.Name == oldName)
                    named.Name = account.Name;
            }
        }

        var group = input.Group ?? account.Group;
        if (group != account.Group) await ChangeGroupAsync(account, group, input.Loan);
        account.TrackingKind = RequireTrackingKind(group, input.TrackingKind ?? (group == AccountGroup.Tracking ? account.TrackingKind : null));

        if (input.Loan is LoanInput loan)
        {
            if (group != AccountGroup.Loan) throw ApiProblem.BadInput("Only a loan account takes loan terms.");
            var terms = await db.Set<LoanTerms>().FirstOrDefaultAsync(t => t.AccountId == id);
            LoanRepaymentBill.Terms? before = terms is null ? null : new(terms.RepaymentCents, terms.Frequency, terms.NextDue);
            if (terms is null)
            {
                terms = new LoanTerms { AccountId = id };
                db.Add(terms);
            }
            await ApplyLoanTermsAsync(account, terms, loan);
            await LoanRepaymentBill.SyncAsync(db, account, before, terms, Today());
            if (loan.RateBasisPoints is int rate) await ChangeRateAsync(id, rate, DateBounds.Check(input.RateFrom ?? Today(), "rateFrom"));
        }

        await db.SaveChangesAsync();
    }

    public async Task CloseAsync(Guid id)
    {
        var account = await FindAsync(id);
        var totals = await AccountBalances.ForAccountAsync(db, account);
        // A tracking account's balance is a valuation, not money held, so it may close at any value (SPEC 4.8).
        if (account.Group != AccountGroup.Tracking && totals.BalanceCents != 0)
            throw ApiProblem.Conflict($"{account.Name} has a balance of {CentsText.Format(totals.BalanceCents)}. An account can only be closed at zero.");
        account.IsClosed = true;
        await LoanRepaymentBill.SetActiveAsync(db, account, false, Today());
        await db.SaveChangesAsync();
    }

    public async Task ReopenAsync(Guid id)
    {
        var account = await FindAsync(id);
        // Reopening an open account does nothing: the bill's start only moves on a real return from being closed.
        if (!account.IsClosed) return;
        account.IsClosed = false;
        await LoanRepaymentBill.SetActiveAsync(db, account, true, Today());
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// An account's group can change only while it has no transactions. The payment category and loan terms
    /// follow the new group.
    /// </summary>
    private async Task ChangeGroupAsync(Account account, AccountGroup group, LoanInput? loan)
    {
        if (await db.Set<Transaction>().AnyAsync(t => t.AccountId == account.Id))
            throw ApiProblem.Conflict($"{account.Name} has transactions, so its kind cannot change.");
        if (group == AccountGroup.Loan && loan is null)
            throw ApiProblem.BadInput("A loan needs its terms: rateBasisPoints, repaymentCents, frequency and nextDue.");

        if (PaymentCategories.KindFor(account.Group) != PaymentCategories.KindFor(group))
        {
            // The loan's repayment bill goes with its category. The account has no transactions, so nothing is linked to it.
            if (account.PaymentCategoryId is Guid oldCategoryId)
                db.RemoveRange(await db.Set<ScheduledItem>().Where(s => s.CategoryId == oldCategoryId).ToListAsync());
            await PaymentCategories.RemoveForAsync(db, account);
            account.Group = group;
            if (PaymentCategories.KindFor(group) is not null) await PaymentCategories.CreateForAsync(db, account);
        }
        if (group != AccountGroup.Loan)
        {
            db.RemoveRange(await db.Set<LoanTerms>().Where(t => t.AccountId == account.Id).ToListAsync());
            db.RemoveRange(await db.Set<LoanRate>().Where(r => r.AccountId == account.Id).ToListAsync());
        }
        account.Group = group;
    }

    private async Task ApplyLoanTermsAsync(Account account, LoanTerms terms, LoanInput loan)
    {
        terms.RepaymentCents = loan.RepaymentCents ?? throw ApiProblem.BadInput("loan.repaymentCents is required.");
        if (terms.RepaymentCents < 0) throw ApiProblem.BadInput("A repayment cannot be negative.");
        terms.Frequency = loan.Frequency ?? throw ApiProblem.BadInput("loan.frequency is required: weekly, fortnightly or monthly.");
        terms.NextDue = DateBounds.Check(loan.NextDue ?? throw ApiProblem.BadInput("loan.nextDue is required."), "loan.nextDue");
        if (loan.OffsetAccountId is Guid offsetId)
        {
            var offset = await db.Set<Account>().FindAsync(offsetId) ?? throw ApiProblem.BadInput($"There is no account with id {offsetId}.");
            if (offset.Group != AccountGroup.Cash || offset.Id == account.Id)
                throw ApiProblem.BadInput($"{offset.Name} cannot offset this loan; an offset must be a cash account.");
        }
        terms.OffsetAccountId = loan.OffsetAccountId;
    }

    /// <summary>A rate change adds to the history from a date; earlier entries are never rewritten.</summary>
    private async Task ChangeRateAsync(Guid accountId, int rate, DateOnly from)
    {
        if (rate < 0) throw ApiProblem.BadInput("A loan rate cannot be negative.");
        var history = await db.Set<LoanRate>().Where(r => r.AccountId == accountId).ToListAsync();
        if (CurrentRate(history, from) == rate) return;
        var sameDay = history.FirstOrDefault(r => r.FromDate == from);
        if (sameDay is not null) sameDay.RateBasisPoints = rate;
        else db.Add(new LoanRate { AccountId = accountId, FromDate = from, RateBasisPoints = rate });
    }

    /// <summary>The rate on a date: the latest entry on or before it, or the earliest if the date is before them all.</summary>
    private static int? CurrentRate(IReadOnlyCollection<LoanRate> history, DateOnly on) =>
        (history.Where(r => r.FromDate <= on).MaxBy(r => r.FromDate) ?? history.MinBy(r => r.FromDate))?.RateBasisPoints;

    private async Task<Dictionary<Guid, AccountView>> ViewsAsync(IReadOnlyCollection<Account> accounts)
    {
        var totals = await AccountBalances.ForAccountsAsync(db, accounts);
        var lastReconciled = (await db.Set<Reconciliation>().ToListAsync())
            .GroupBy(r => r.AccountId)
            .ToDictionary(g => g.Key, g => g.Max(r => r.At));
        var terms = await db.Set<LoanTerms>().ToDictionaryAsync(t => t.AccountId);
        var rates = (await db.Set<LoanRate>().ToListAsync()).ToLookup(r => r.AccountId);
        var today = Today();
        // A loan's next repayment is its bill's next unpaid occurrence, so it moves on as repayments are recorded.
        var bills = (await db.Set<ScheduledItem>().AsNoTracking().Where(s => s.Kind == ScheduledKind.Bill && s.IsActive).ToListAsync())
            .GroupBy(s => s.CategoryId!.Value).ToDictionary(g => g.Key, g => g.First());
        var settlements = bills.Count == 0 ? null : await Settlements.LoadAsync(db);
        DateOnly NextDue(Account a, LoanTerms t) =>
            a.PaymentCategoryId is Guid categoryId && bills.GetValueOrDefault(categoryId) is { } bill && settlements is not null
                ? ScheduledRules.NextDue(bill, settlements, today) ?? t.NextDue
                : t.NextDue;

        return accounts.ToDictionary(a => a.Id, a =>
        {
            var total = totals[a.Id];
            var loan = terms.GetValueOrDefault(a.Id) is LoanTerms t
                ? new LoanView(CurrentRate(rates[a.Id].ToList(), today), t.RepaymentCents, t.Frequency, NextDue(a, t), t.OffsetAccountId)
                : null;
            return new AccountView(
                a.Id, a.BudgetId, a.Name, a.Group, a.TrackingKind, total.BalanceCents, total.ClearedBalanceCents, a.IsClosed, total.HasTransactions,
                a.PaymentCategoryId, lastReconciled.TryGetValue(a.Id, out var at) ? at : null, loan);
        });
    }

    private async Task<Account> FindAsync(Guid id) =>
        await db.Set<Account>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no account with id {id}.");

    private static TrackingKind? RequireTrackingKind(AccountGroup group, TrackingKind? kind) => group switch
    {
        AccountGroup.Tracking => kind ?? throw ApiProblem.BadInput("A tracking account needs a trackingKind: property, super or investment."),
        _ when kind is not null => throw ApiProblem.BadInput("Only a tracking account takes a trackingKind."),
        _ => null,
    };

    private static string RequireName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? throw ApiProblem.BadInput("A name is required.") : FieldLimits.Check(name.Trim(), FieldLimits.Name, "name")!;

    private DateOnly Today() => Today(time);

    /// <summary>Today's date in the server's time zone, from the clock in DI so tests can fix it.</summary>
    internal static DateOnly Today(TimeProvider time) => Scheduled.Clock.Today(time);
}
