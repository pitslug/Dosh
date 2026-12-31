using Budgeting.Api.Auth;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Accounts;

/// <summary>
/// Adds, edits, closes and lists accounts. Each account read carries its bank feed (docs/SPEC.md 4.18): the link view for an
/// admin (<c>bankFeed</c>), and whether the feed is stopped for everyone (<c>bankFeedStopped</c>).
/// </summary>
public sealed class AccountService(AppDbContext db, TimeProvider time, Budget.BudgetSnapshotLoader budget, BankFeedKeys bankFeedKeys,
    IHttpContextAccessor http, IAuthorizationService authorization, IServiceProvider services)
{
    /// <summary>A kind change asked of a tracking account (docs/SPEC.md 4.29).</summary>
    public const string TrackingKindFixedCode = "tracking_kind_fixed";

    public const string TrackingKindFixedText = "A tracking account cannot change kind. Close it and add a new account.";

    public async Task<List<AccountView>> ListAsync()
    {
        var accounts = await db.Set<Account>().ToListAsync();
        var views = await ViewsAsync(accounts);
        return accounts
            .OrderBy(a => a.SortOrder).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Id)
            .Select(a => views[a.Id])
            .ToList();
    }

    public async Task<AccountView> GetAsync(Guid id) => (await ViewsAsync([await FindAsync(id)])).Values.Single();

    /// <summary>
    /// Adds an account with its opening figure: a starting transaction for a budget account (skipped when the
    /// figure is zero) or the first valuation for a tracking account. A card or loan also gets its payment
    /// category, and a loan its terms, its first rate and its repayment as a bill on that category.
    /// </summary>
    public async Task<Guid> CreateAsync(CreateAccountInput input, CancellationToken ct = default)
    {
        var name = RequireName(input.Name);
        var group = input.Group ?? throw ApiProblem.BadInput("group is required: cash, credit, loan or tracking.");
        if (input.BankLink is { } bankLink) return await CreateLinkedAsync(input, name, group, bankLink, ct);
        var asAt = DateBounds.Check(input.AsAt ?? throw ApiProblem.BadInput("asAt is required: the date of the opening figure."), "asAt");
        var opening = input.OpeningCents ?? 0;
        var trackingKind = RequireTrackingKind(group, input.TrackingKind);
        // A tracking account's opening figure is its first valuation, held to a valuation's rules (docs/SPEC.md 4.29).
        if (group == AccountGroup.Tracking)
        {
            Valuations.ValuationService.CheckDate(asAt, "asAt", Today());
            Valuations.ValuationService.CheckAmount(opening, "The opening figure");
        }
        // Only an import may add a loan without its terms (SPEC 4.8); by hand they come with the loan.
        RequireTermsForLoan(group, input.Loan);
        // A card's or loan's name is its payment category's, so it is held to one name, one category (owner, 3 December 2026).
        if (PaymentCategories.KindFor(group) is not null) await CategoryService.RequireNameFreeAsync(db, name, selfId: null);

        var account = await AccountCreation.AddAsync(db,
            new NewAccount(name, group, trackingKind) { AsAt = asAt, OpeningCents = opening, Loan = input.Loan }, Today());
        await db.SaveChangesAsync();
        return account.Id;
    }

    /// <summary>
    /// A new account with its bank feed, in one save (docs/SPEC.md 4.18 "Link"): admins only, a cash account, a card or a loan. The
    /// bank is read before anything is staged; the account then gets no opening figure of its own, because its starting
    /// balance is the bank's current balance less the rows the link brings in.
    /// </summary>
    private async Task<Guid> CreateLinkedAsync(CreateAccountInput input, string name, AccountGroup group, BankLinkInput bankLink, CancellationToken ct)
    {
        if (!await IsAdminAsync()) throw ApiProblem.Forbidden(BankLinking.ForbiddenText);
        if (!BankLinking.TakesFeed(group)) throw ApiProblem.BadInput(BankLinking.KindText, BankLinking.KindCode);
        var trackingKind = RequireTrackingKind(group, input.TrackingKind);
        RequireTermsForLoan(group, input.Loan);
        if ((input.OpeningCents ?? 0) != 0) throw ApiProblem.BadInput(BankLinking.OpeningText);
        if (PaymentCategories.KindFor(group) is not null) await CategoryService.RequireNameFreeAsync(db, name, selfId: null);
        // Judged before the bank is asked: that renews the connection's token, whatever is refused afterwards.
        if (input.Loan is LoanInput loan) await AccountCreation.CheckFirstTermsAsync(db, loan);

        var linking = services.GetRequiredService<BankLinking>();
        using var prepared = await linking.PrepareAsync(bankLink, needsBalance: true, newAccount: true, ct);
        var account = await AccountCreation.AddAsync(db,
            // A loan's first rate holds from the day its starting balance is dated.
            new NewAccount(name, group, trackingKind) { Loan = input.Loan, RateFrom = prepared.StartDate.AddDays(-1) }, Today());
        await linking.CommitAsync(prepared, account, accountIsNew: true, ct);
        return account.Id;
    }

    /// <summary>A loan added by hand comes with its terms (only an import may leave them out, SPEC 4.8), and nothing else takes any.</summary>
    private static void RequireTermsForLoan(AccountGroup group, LoanInput? loan)
    {
        if (group == AccountGroup.Loan && loan is null)
            throw ApiProblem.BadInput("A loan needs its terms: rateBasisPoints, repaymentCents, frequency and nextDue.");
        if (group != AccountGroup.Loan && loan is not null) throw ApiProblem.BadInput("Only a loan account takes loan terms.");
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
        // A tracking account keeps its kind (owner, 21 December 2026): its value is its valuations, which no other kind reads,
        // so a new kind starts as a new account. Its own kind sent back is no change.
        if (account.Group == AccountGroup.Tracking && input.Group is { } asked && asked != AccountGroup.Tracking)
            throw ApiProblem.BadInput(TrackingKindFixedText, TrackingKindFixedCode);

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
        // A bank feed is judged on the account's kind, so a linked account keeps it until the feed is stopped (docs/SPEC.md 4.18).
        if (group != account.Group && await db.Set<BankLink>().AnyAsync(l => l.AccountId == id))
            throw ApiProblem.BadInput(BankLinking.KindChangeText, BankLinking.KindCode);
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
    /// Orders one group's open accounts (docs/SPEC.md 4.32): exactly those accounts, numbered in the order sent, in one
    /// serialisable save. Every account of the list is held at its tokens (<see cref="Account.HoldKind"/>), even one whose
    /// number stays, so a close or kind change landing after the read fails the save: 409 <c>order_changed</c>, nothing saved.
    /// A closed account keeps its number.
    /// </summary>
    public Task OrderAsync(AccountOrderInput input)
    {
        var group = input.Group ?? throw ApiProblem.BadInput("group is required: cash, credit, loan or tracking.");
        var ids = ListOrder.RequireIds(input.Ids);
        var from = ListOrder.RequireFrom(input.From);
        return ListOrder.SaveAsync(db, async () =>
        {
            var accounts = await db.Set<Account>().Where(a => a.Group == group && !a.IsClosed).ToListAsync();
            ListOrder.Apply(accounts, ids, from, a => a.Id, a => a.SortOrder, a => a.Name, (a, order) => a.SortOrder = order);
            foreach (var account in accounts) Account.HoldKind(db, account);
        });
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
        catch (Exception busy) when (Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(busy))
        {
            // A lock wait that ran out is not another person's change: never retried, never worded as one (docs/SPEC.md 4.33).
            throw ApiProblem.DatabaseBusy();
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
        throw ApiProblem.Conflict(Serialisable.ClashText);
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
        LoanRate.Check(rate);
        var history = await db.Set<LoanRate>().Where(r => r.AccountId == accountId).ToListAsync();
        if (CurrentRate(history, from) == rate) return;
        var sameDay = history.FirstOrDefault(r => r.FromDate == from);
        if (sameDay is not null) sameDay.RateBasisPoints = rate;
        else db.Add(new LoanRate { AccountId = accountId, FromDate = from, RateBasisPoints = rate });
    }

    /// <summary>A loan's rates, oldest first (docs/SPEC.md 4.25).</summary>
    public async Task<List<LoanRateView>> RatesAsync(Guid id)
    {
        await RequireLoanAsync(id);
        return (await db.Set<LoanRate>().AsNoTracking().Where(r => r.AccountId == id).OrderBy(r => r.FromDate).ToListAsync())
            .Select(r => new LoanRateView(r.Id, r.FromDate, r.RateBasisPoints)).ToList();
    }

    /// <summary>Adds a rate, or replaces the one starting that day. Serialisable. No undo step, like every change to a loan's terms.</summary>
    public Task<List<LoanRateView>> SetRateAsync(Guid id, LoanRateInput input) => OneNeed.SerialisableAsync(db, async () =>
    {
        await RequireLoanAsync(id);
        var from = DateBounds.Check(input.FromDate ?? throw ApiProblem.BadInput("fromDate is required."), "fromDate");
        var rate = LoanRate.Check(input.RateBasisPoints ?? throw ApiProblem.BadInput("rateBasisPoints is required."));
        if (await db.Set<LoanRate>().FirstOrDefaultAsync(r => r.AccountId == id && r.FromDate == from) is { } sameDay) sameDay.RateBasisPoints = rate;
        else db.Add(new LoanRate { AccountId = id, FromDate = from, RateBasisPoints = rate });
        await db.SaveChangesAsync();
        return await RatesAsync(id);
    });

    /// <summary>Removes a rate, never a loan's last. Serialisable, so two removals at once cannot each leave the other's to keep.</summary>
    public Task<List<LoanRateView>> RemoveRateAsync(Guid id, Guid rateId) => OneNeed.SerialisableAsync(db, async () =>
    {
        await RequireLoanAsync(id);
        var rates = await db.Set<LoanRate>().Where(r => r.AccountId == id).ToListAsync();
        var rate = rates.FirstOrDefault(r => r.Id == rateId) ?? throw ApiProblem.NotFound("There is no such rate on this loan.");
        if (rates.Count == 1) throw ApiProblem.Conflict("A loan keeps at least one rate.");
        db.Remove(rate);
        await db.SaveChangesAsync();
        return await RatesAsync(id);
    });

    private async Task RequireLoanAsync(Guid id)
    {
        if ((await FindAsync(id)).Group != AccountGroup.Loan) throw ApiProblem.BadInput("Only a loan account has rates.");
    }

    /// <summary>The rate on a date: the latest entry on or before it, or the earliest if the date is before them all.</summary>
    private static int? CurrentRate(IReadOnlyCollection<LoanRate> history, DateOnly on) =>
        (history.Where(r => r.FromDate <= on).MaxBy(r => r.FromDate) ?? history.MinBy(r => r.FromDate))?.RateBasisPoints;

    private async Task<Dictionary<Guid, AccountView>> ViewsAsync(IReadOnlyCollection<Account> accounts)
    {
        var totals = await AccountBalances.ForAccountsAsync(db, accounts);
        var owingToday = await AccountBalances.OwingTodayAsync(db, accounts, Today());
        var attention = await AccountAttention.ForAccountsAsync(db, accounts);
        var lastReconciled = (await db.Set<Reconciliation>().ToListAsync())
            .GroupBy(r => r.AccountId)
            .ToDictionary(g => g.Key, g => g.Max(r => r.At));
        var terms = await db.Set<LoanTerms>().ToDictionaryAsync(t => t.AccountId);
        var rates = (await db.Set<LoanRate>().ToListAsync()).ToLookup(r => r.AccountId);
        var today = Today();
        // The bank feed: every linked account's view, given whole to an admin; a member learns only whether it stopped.
        var feeds = await BankFeedAccountView.ForAccountsAsync(db, bankFeedKeys, time.LocalTimeZone, services.GetRequiredService<BankFeedOptions>());
        var admin = feeds.Count > 0 && await IsAdminAsync();
        // A loan's next repayment has one holder at a time (docs/SPEC.md 4.2, 4.8): the need by a date its payment category
        // shows (OneNeed.ShownByCategory: a readable Need row wins; anything holding a word the app does not know is left out,
        // StoredShapes), read as its next date on or after today and its start, on or off; with none shown, the date on the
        // terms. A repayment moves neither.
        var bills = OneNeed.ShownByCategory(
                (await db.Set<ScheduledItem>().AsNoTracking().Where(s => s.Kind == ScheduledKind.Bill).ToListAsync()).Where(StoredShapes.IsReadable),
                await db.Set<Need>().AsNoTracking().ToListAsync());
        DateOnly? NextDue(Account a, LoanTerms t) =>
            a.PaymentCategoryId is Guid categoryId && bills.GetValueOrDefault(categoryId) is { } bill
                ? LoanRepaymentBill.NextDueOf(bill, today)
                : t.OwnNextDue;

        return accounts.ToDictionary(a => a.Id, a =>
        {
            var total = totals[a.Id];
            var loan = terms.GetValueOrDefault(a.Id) is LoanTerms t
                ? new LoanView(CurrentRate(rates[a.Id].ToList(), today), t.RepaymentCents, t.Frequency, NextDue(a, t), t.OffsetAccountId)
                : null;
            return new AccountView(
                a.Id, a.BudgetId, a.Name, a.Group, a.TrackingKind, total.BalanceCents, total.ClearedBalanceCents, total.ToApproveCents, total.NotClearedCents, a.IsClosed, total.HasTransactions,
                attention.GetValueOrDefault(a.Id), a.PaymentCategoryId, lastReconciled.TryGetValue(a.Id, out var at) ? at : null, loan,
                admin ? feeds.GetValueOrDefault(a.Id) : null, feeds.GetValueOrDefault(a.Id)?.Stopped ?? false,
                owingToday.TryGetValue(a.Id, out var owing) ? owing : null);
        });
    }

    /// <summary>Whether the person making this request is an admin (<see cref="AuthNames.AdminPolicy"/>).</summary>
    private async Task<bool> IsAdminAsync() =>
        http.HttpContext is { } context && (await authorization.AuthorizeAsync(context.User, AuthNames.AdminPolicy)).Succeeded;

    private async Task<Account> FindAsync(Guid id) =>
        await db.Set<Account>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no account with id {id}.");

    private static TrackingKind? RequireTrackingKind(AccountGroup group, TrackingKind? kind) => AccountCreation.RequireTrackingKind(group, kind);

    private static string RequireName(string? name) => AccountCreation.RequireName(name);

    private DateOnly Today() => Today(time);

    /// <summary>Today's date in the server's time zone, from the clock in DI so tests can fix it.</summary>
    internal static DateOnly Today(TimeProvider time) => Scheduled.Clock.Today(time);
}
