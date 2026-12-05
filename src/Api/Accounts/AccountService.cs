using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Accounts;

/// <summary>Adds, edits, closes and lists accounts.</summary>
public sealed class AccountService(AppDbContext db, TimeProvider time, Budget.BudgetSnapshotLoader budget)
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
        // Only an import may add a loan without its terms (SPEC 4.8); by hand they come with the loan.
        if (group == AccountGroup.Loan && input.Loan is null)
            throw ApiProblem.BadInput("A loan needs its terms: rateBasisPoints, repaymentCents, frequency and nextDue.");
        if (group != AccountGroup.Loan && input.Loan is not null) throw ApiProblem.BadInput("Only a loan account takes loan terms.");
        // A card's or loan's name is its payment category's, so it is held to one name, one category (owner, 3 December 2026).
        if (PaymentCategories.KindFor(group) is not null) await CategoryService.RequireNameFreeAsync(db, name, selfId: null);

        var account = await AccountCreation.AddAsync(db,
            new NewAccount(name, group, trackingKind) { AsAt = asAt, OpeningCents = opening, Loan = input.Loan }, Today());
        await db.SaveChangesAsync();
        return account.Id;
    }

    /// <summary>
    /// An edit that sends loan terms or a kind may create, change or remove the loan's repayment need by a date, so it runs
    /// in the need write's serialisable transaction (<see cref="OneNeed"/>). Any other edit runs as before.
    /// </summary>
    public Task UpdateAsync(Guid id, UpdateAccountInput input) => input.Loan is not null || input.Group is not null
        ? OneNeed.SerialisableAsync(db, async () =>
        {
            await UpdateInTransactionAsync(id, input);
            return true;
        })
        : UpdateInTransactionAsync(id, input);

    private async Task UpdateInTransactionAsync(Guid id, UpdateAccountInput input)
    {
        var account = await FindAsync(id);

        // A card's or loan's name is its payment category's: a new name, or a kind that gives the account a payment category
        // under its name, is held to one name, one category before anything changes (owner, 3 December 2026). Its own
        // payment category does not count against it.
        var newName = input.Name is null ? null : RequireName(input.Name);
        var newGroup = input.Group ?? account.Group;
        if (PaymentCategories.KindFor(newGroup) is not null
            && ((newName is not null && !string.Equals(newName, account.Name, StringComparison.Ordinal))
                || PaymentCategories.KindFor(newGroup) != PaymentCategories.KindFor(account.Group)))
            await CategoryService.RequireNameFreeAsync(db, newName ?? account.Name, account.PaymentCategoryId);

        if (newName is not null)
        {
            account.Name = newName;
            // The loan's repayment need is named after this category when read, so nothing else is renamed.
            if (account.PaymentCategoryId is Guid paymentId && await db.Set<Category>().FindAsync(paymentId) is Category payment)
                payment.Name = account.Name;
        }

        var group = input.Group ?? account.Group;
        if (group != account.Group) await ChangeGroupAsync(account, group, input.Loan);
        account.TrackingKind = RequireTrackingKind(group, input.TrackingKind ?? (group == AccountGroup.Tracking ? account.TrackingKind : null));

        if (input.Loan is LoanInput loan)
        {
            if (group != AccountGroup.Loan) throw ApiProblem.BadInput("Only a loan account takes loan terms.");
            var terms = await db.Set<LoanTerms>().FirstOrDefaultAsync(t => t.AccountId == id);
            LoanRepaymentBill.Terms? before = terms is null ? null : new(terms.RepaymentCents, terms.Frequency);
            if (terms is null)
            {
                terms = new LoanTerms { AccountId = id };
                db.Add(terms);
            }
            // The date is sent only when the owner moves the next repayment (or with a loan's first terms).
            var nextDue = await AccountCreation.ApplyLoanTermsAsync(db, account, terms, loan, firstTerms: before is null);
            await LoanRepaymentBill.SyncAsync(db, account, before, terms, nextDue, Today());
            if (loan.RateBasisPoints is int rate) await ChangeRateAsync(id, rate, DateBounds.Check(input.RateFrom ?? Today(), "rateFrom"));
        }

        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Closes the account (SPEC 4.8). The balance, the money ahead in its payment category (whether to hide it) and the save
    /// run in one serialisable transaction, so a write putting money into the payment category meanwhile makes one of the two
    /// fail. A close that loses to another close of the same account answers as the no-op it would have been.
    /// </summary>
    public async Task CloseAsync(Guid id)
    {
        var account = await FindAsync(id);
        if (account.IsClosed) return;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            await AccountCreation.CloseAsync(db, account, Today(), new Budget.MoneyAheadOnce(budget));
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch (Exception e) when (e is DbUpdateConcurrencyException || Budget.BudgetService.IsSerialisationClash(e))
        {
            await AnswerClashAsync(id, closed: true);
        }
    }

    /// <summary>Reopens the account; a reopen that loses to another reopen answers as the no-op it would have been.</summary>
    public async Task ReopenAsync(Guid id)
    {
        var account = await FindAsync(id);
        // Reopening an open account does nothing: the bill's start only moves, and the payment category is only shown, on a
        // real return from being closed.
        if (!account.IsClosed) return;
        account.IsClosed = false;
        await LoanRepaymentBill.SetActiveAsync(db, account, true, Today());
        await PaymentCategories.ShowOnReopenAsync(db, account);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            await AnswerClashAsync(id, closed: false);
        }
    }

    /// <summary>
    /// After a close or reopen failed on a clash (<see cref="Account.IsClosed"/> is a concurrency token): when the account
    /// is now in the state asked for, another request did the same thing, so this one is the no-op it would have been (a
    /// state change already in that state does nothing); otherwise the 409 "try again". Nothing of this request was saved.
    /// </summary>
    private async Task AnswerClashAsync(Guid id, bool closed)
    {
        db.ChangeTracker.Clear();
        if (await db.Set<Account>().AsNoTracking().AnyAsync(a => a.Id == id && a.IsClosed == closed)) return;
        throw ApiProblem.Conflict("This change clashed with another change made at the same time. Nothing was saved; try again.");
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
            // A closed account's payment category starts hidden, as closing it would have left it; reopening shows it.
            if (PaymentCategories.KindFor(group) is not null) await PaymentCategories.CreateForAsync(db, account, hidden: account.IsClosed);
        }
        if (group != AccountGroup.Loan)
        {
            db.RemoveRange(await db.Set<LoanTerms>().Where(t => t.AccountId == account.Id).ToListAsync());
            db.RemoveRange(await db.Set<LoanRate>().Where(r => r.AccountId == account.Id).ToListAsync());
        }
        account.Group = group;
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
        var attention = await AccountAttention.ForAccountsAsync(db, accounts);
        var lastReconciled = (await db.Set<Reconciliation>().ToListAsync())
            .GroupBy(r => r.AccountId)
            .ToDictionary(g => g.Key, g => g.Max(r => r.At));
        var terms = await db.Set<LoanTerms>().ToDictionaryAsync(t => t.AccountId);
        var rates = (await db.Set<LoanRate>().ToListAsync()).ToLookup(r => r.AccountId);
        var today = Today();
        // A loan's next repayment is its repayment need's next date (docs/SPEC.md 4.2: its first occurrence on or after
        // today and its start date, active or not), the need being the only holder of the schedule; a repayment moves it not.
        // The repayment need the reads show (OneNeed.ShownByCategory: a Need row wins). With none (deleted, replaced by a
        // weekly, fortnightly or monthly need, or holding a word the app does not know, StoredShapes) there is no date,
        // apart from a loan still waiting for the start-up backfill, which reads the date it was saved with.
        var bills = OneNeed.ShownByCategory(
                (await db.Set<ScheduledItem>().AsNoTracking().Where(s => s.Kind == ScheduledKind.Bill).ToListAsync()).Where(StoredShapes.IsReadable),
                await db.Set<Need>().AsNoTracking().Select(n => n.CategoryId).ToListAsync());
        DateOnly? NextDue(Account a, LoanTerms t) =>
            a.PaymentCategoryId is Guid categoryId && bills.GetValueOrDefault(categoryId) is { } bill
                ? LoanRepaymentBill.NextDueOf(bill, today)
                : t.PendingNextDue;

        return accounts.ToDictionary(a => a.Id, a =>
        {
            var total = totals[a.Id];
            var loan = terms.GetValueOrDefault(a.Id) is LoanTerms t
                ? new LoanView(CurrentRate(rates[a.Id].ToList(), today), t.RepaymentCents, t.Frequency, NextDue(a, t), t.OffsetAccountId)
                : null;
            return new AccountView(
                a.Id, a.BudgetId, a.Name, a.Group, a.TrackingKind, total.BalanceCents, total.ClearedBalanceCents, a.IsClosed, total.HasTransactions,
                attention.GetValueOrDefault(a.Id), a.PaymentCategoryId, lastReconciled.TryGetValue(a.Id, out var at) ? at : null, loan);
        });
    }

    private async Task<Account> FindAsync(Guid id) =>
        await db.Set<Account>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no account with id {id}.");

    private static TrackingKind? RequireTrackingKind(AccountGroup group, TrackingKind? kind) => AccountCreation.RequireTrackingKind(group, kind);

    private static string RequireName(string? name) => AccountCreation.RequireName(name);

    private DateOnly Today() => Today(time);

    /// <summary>Today's date in the server's time zone, from the clock in DI so tests can fix it.</summary>
    internal static DateOnly Today(TimeProvider time) => Scheduled.Clock.Today(time);
}
