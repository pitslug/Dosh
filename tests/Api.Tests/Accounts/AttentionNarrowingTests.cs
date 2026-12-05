using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Ingest.ImportKit;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// The attention count reads only rows that could count (SPEC 4.2), and that narrowing never drops a row the rule
/// (<see cref="TransactionRules.CountsForAttention"/>) would count. Each test uses a fresh database. All data is invented.
/// </summary>
public class AttentionNarrowingTests
{
    private static readonly object Loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };

    private static async Task<(Dictionary<Guid, int> Narrowed, Dictionary<Guid, int> Unnarrowed, int NarrowedRows, int AllRows)> CompareAsync(
        TestHost host, IReadOnlyCollection<Guid> accountIds)
    {
        var result = default((Dictionary<Guid, int>, Dictionary<Guid, int>, int, int));
        await host.WithDbAsync(async db =>
        {
            var groups = await db.Set<Account>().ToDictionaryAsync(a => a.Id, a => new AttentionAccount(a.Group, a.IsClosed));
            var ids = accountIds.ToList();
            var narrowed = AccountAttention.Candidates(db, groups, ids);
            var all = db.Set<Transaction>().Where(t => t.SplitParentId == null && ids.Contains(t.AccountId));
            result = (await AccountAttention.CountAsync(db, narrowed, groups), await AccountAttention.CountAsync(db, all, groups),
                await narrowed.CountAsync(), await all.CountAsync());
        });
        return result;
    }

    private static List<KeyValuePair<Guid, int>> Sorted(Dictionary<Guid, int> counts) => counts.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key).ToList();

    [Fact]
    public async Task The_narrowed_read_counts_exactly_what_the_rule_counts_over_every_row_of_every_kind()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        var cashA = await api.CreateAccount("Kind Cash A", openingCents: 100000);
        var cashB = await api.CreateAccount("Kind Cash B", openingCents: 50000);
        var cardC = await api.CreateAccount("Kind Card C", group: "credit", openingCents: -20000);
        var cardD = await api.CreateAccount("Kind Card D", group: "credit");
        var balancedCard = await api.CreateAccount("Kind Card Balanced", group: "credit", openingCents: -30000);
        var loan = await api.CreateAccount("Kind Loan", group: "loan", openingCents: -1000000, loan: Loan);
        var tracking = await api.CreateAccount("Kind Shares", group: "tracking", trackingKind: "investment", openingCents: 100000);
        var loan2 = await api.CreateAccount("Kind Loan Two", group: "loan", openingCents: -500000, loan: Loan);
        var tracking2 = await api.CreateAccount("Kind House", group: "tracking", trackingKind: "property", openingCents: 500000);
        var food = await api.NewCategory("Kind Food");
        var fuel = await api.NewCategory("Kind Fuel");
        var n = 0;
        string Id() => $"kind:{++n}";

        // The groups come from the enum itself, so a group added later cannot escape the comparison.
        var byGroup = new Dictionary<AccountGroup, (Guid First, Guid Second)>
        {
            [AccountGroup.Cash] = (cashA, cashB), [AccountGroup.Credit] = (cardC, cardD), [AccountGroup.Loan] = (loan, loan2), [AccountGroup.Tracking] = (tracking, tracking2),
        };
        var groups = Enum.GetValues<AccountGroup>();
        Assert.Equal(groups.Order(), byGroup.Keys.Order());

        // Plain rows on an account of every group (TransactionRules.PlainRowTakesNoCategory). Ingest and imports never write
        // a plain row on a tracking account, so there they are typed in by hand: categorised, cleared or not, and one whose
        // category was then taken off while uncleared (the shape check asks a plain tracking row for one only to be cleared).
        var trackingAccount = byGroup[AccountGroup.Tracking].First;
        foreach (var cleared in new[] { false, true })
            await api.CreateTransaction(new { accountId = trackingAccount, date = "2026-11-10", amountCents = -2500, payeeName = "Kind Broker", categoryId = food, cleared });
        var uncategorisedTracking = await api.CreateTransaction(new { accountId = trackingAccount, date = "2026-11-11", amountCents = -2600, payeeName = "Kind Broker", categoryId = food });
        await api.Ok(api.Patch($"/api/transactions/{uncategorisedTracking.GetProperty("id").GetGuid()}", new { categoryId = (Guid?)null }));
        await host.WithDbAsync(async db => Assert.True(await db.Set<Transaction>().AnyAsync(t =>
            t.AccountId == trackingAccount && t.TransferAccountId == null && t.CategoryId == null && !t.IsStartingBalance), "a plain uncategorised tracking row should be stored"));
        // Elsewhere through an import: categorised or not, approved or waiting; income and splits, approved or waiting.
        foreach (var account in groups.Where(g => g != AccountGroup.Tracking).Select(g => byGroup[g].First))
        {
            foreach (var waiting in new[] { false, true })
            {
                await AddAsync(host.Services, Plain(account, Id(), categoryId: food, needsApproval: waiting));
                await AddAsync(host.Services, Plain(account, Id(), needsApproval: waiting));
                await AddAsync(host.Services, Plain(account, Id(), -3000, needsApproval: waiting) with
                {
                    Splits = [new SplitInput(food, -2000, null), new SplitInput(fuel, -1000, null)],
                });
                if (account == cashA) await AddAsync(host.Services, Plain(account, Id(), 5000, needsApproval: waiting) with { IsIncome = true });
            }
        }
        // A starting balance waiting for approval, alongside the approved ones every account above was opened with.
        await AddAsync(host.Services, Plain(cashB, Id(), 2000, payeeName: null) with { IsStartingBalance = true });
        // A balancing row on a card.
        await api.Ok(api.Post($"/api/accounts/{balancedCard}/reconcile", new { bankBalanceCents = -31000, addBalancingTransaction = true }));

        // Transfers between every allowed pairing of groups, both directions, with the far leg approved or waiting;
        // where the transfer carries a budget effect, with and without a category.
        // The pairings come from the transfer rule itself, so a pairing it starts to allow cannot escape the comparison.
        var pairs = new List<(Guid X, Guid Y, bool Effect)>();
        for (var i = 0; i < groups.Length; i++)
            for (var j = i; j < groups.Length; j++)
                if (TransactionRules.IsAllowedTransfer(groups[i], groups[j]))
                    pairs.Add((byGroup[groups[i]].First, i == j ? byGroup[groups[j]].Second : byGroup[groups[j]].First,
                        !TransactionRules.IsTransferWithoutBudgetEffect(groups[i], groups[j])));
        Assert.Contains(pairs, p => p.X == cashA && p.Y == loan);
        foreach (var (x, y, effect) in pairs)
        {
            foreach (var (from, to) in new[] { (x, y), (y, x) })
            {
                foreach (var waiting in new[] { false, true })
                {
                    await AddAsync(host.Services, Transfer(from, Id(), to, Id(), state: TransactionState.Uncleared, otherNeedsApproval: waiting));
                    if (effect)
                        await AddAsync(host.Services, Transfer(from, Id(), to, Id(), categoryId: food, state: TransactionState.Uncleared, otherNeedsApproval: waiting));
                }
            }
        }

        // The same pairings with the far leg missing, and with the far leg kept but on another day so neither is the other's
        // pair (owner, 5 December 2026: a lone leg is judged as the plain row it is), with and without a category where the
        // transfer carries a budget effect.
        var missing = new List<string>();
        var moved = new List<string>();
        foreach (var (x, y, effect) in pairs)
        {
            foreach (var (from, to) in new[] { (x, y), (y, x) })
            {
                foreach (var categoryId in effect ? new Guid?[] { null, food } : [null])
                {
                    var far = Id();
                    missing.Add(far);
                    await AddAsync(host.Services, Transfer(from, Id(), to, far, categoryId: categoryId, state: TransactionState.Uncleared, otherNeedsApproval: false));
                    far = Id();
                    moved.Add(far);
                    await AddAsync(host.Services, Transfer(from, Id(), to, far, categoryId: categoryId, state: TransactionState.Uncleared, otherNeedsApproval: false));
                }
            }
        }
        await host.WithDbAsync(async db =>
        {
            db.RemoveRange(await db.Set<Transaction>().Where(t => t.ImportId != null && missing.Contains(t.ImportId)).ToListAsync());
            foreach (var leg in await db.Set<Transaction>().Where(t => t.ImportId != null && moved.Contains(t.ImportId)).ToListAsync())
                leg.Date = leg.Date.AddDays(1);
            await db.SaveChangesAsync();
        });

        // Legs with a mirroring partner and a third row sharing their pair id (stored directly; no writer makes them): lone by the
        // rule, so the narrowing must still read them. One third row mirrors too (a duplicate of the far leg), one does not.
        foreach (var (from, to) in new[] { (cashA, cashB), (cashA, cardC), (cardC, cardD) })
        {
            foreach (var thirdMirrors in new[] { true, false })
            {
                var near = Id();
                await AddAsync(host.Services, Transfer(from, near, to, Id(), state: TransactionState.Uncleared, otherNeedsApproval: false));
                await host.WithDbAsync(async db =>
                {
                    var leg = await db.Set<Transaction>().SingleAsync(t => t.ImportId == near);
                    db.Add(new Transaction
                    {
                        AccountId = to, Date = thirdMirrors ? leg.Date : leg.Date.AddDays(2), AmountCents = -leg.AmountCents,
                        TransferAccountId = from, TransferPairId = leg.TransferPairId, State = TransactionState.Uncleared,
                        CreatedAt = DateTimeOffset.UtcNow,
                    });
                    await db.SaveChangesAsync();
                });
            }
        }

        // An uncategorised transfer between a loan and a cash account since closed waits on its loan leg instead.
        var closedCash = await api.CreateAccount("Kind Closed Cash", openingCents: 1000);
        await AddAsync(host.Services, Transfer(closedCash, Id(), loan, Id(), -1000, state: TransactionState.Uncleared, otherNeedsApproval: false));
        await api.Ok(api.Post($"/api/accounts/{closedCash}/close", null));

        var accounts = new[] { cashA, cashB, cardC, cardD, balancedCard, loan, tracking, loan2, tracking2, closedCash };
        var (narrowed, unnarrowed, narrowedRows, allRows) = await CompareAsync(host, accounts);

        Assert.Equal(Sorted(unnarrowed), Sorted(narrowed));
        Assert.True(Sorted(unnarrowed).Sum(kv => kv.Value) > 10, "the fixture should hold plenty of rows that count");
        // A transfer between cash and a loan counts once, on its cash leg (owner, 3 December 2026): a loan counts rows waiting
        // for approval, and the one transfer whose cash account is closed.
        var loansWaiting = 0;
        await host.WithDbAsync(async db => loansWaiting = await db.Set<Transaction>()
            .CountAsync(t => t.SplitParentId == null && (t.AccountId == loan || t.AccountId == loan2) && t.NeedsApproval));
        Assert.Equal(loansWaiting + 1, unnarrowed.GetValueOrDefault(loan) + unnarrowed.GetValueOrDefault(loan2));
        Assert.Equal(1, unnarrowed.GetValueOrDefault(closedCash));
        Assert.True(narrowedRows < allRows, $"read {narrowedRows} of {allRows} rows");
    }

    [Fact]
    public async Task A_budget_of_categorised_approved_rows_and_transfers_with_no_budget_effect_reads_only_the_row_that_counts()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        var cash = await api.CreateAccount("Busy Cash", openingCents: 1000000);
        var savings = await api.CreateAccount("Busy Savings", openingCents: 500000);
        var card = await api.CreateAccount("Busy Card", group: "credit", openingCents: -10000);
        var spending = await api.Spending();
        for (var i = 1; i <= 20; i++)
        {
            await api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -100 - i, categoryId = spending, cleared = true });
            await api.CreateTransaction(new { accountId = card, date = "2026-11-05", amountCents = -100 - i, categoryId = spending, cleared = true });
        }
        for (var i = 1; i <= 8; i++)
        {
            await AddAsync(host.Services, Transfer(cash, $"busy:s{i}", savings, $"busy:s{i}-in", state: TransactionState.Cleared, otherNeedsApproval: false));
            await AddAsync(host.Services, Transfer(cash, $"busy:c{i}", card, $"busy:c{i}-in", state: TransactionState.Cleared, otherNeedsApproval: false));
        }
        await api.Ingest(cash, new { importId = "busy:waiting", date = "2026-11-10", amountCents = -2500, payeeName = "Busy Shop" });

        var (narrowed, _, narrowedRows, allRows) = await CompareAsync(host, [cash, savings, card]);

        Assert.Equal(1, narrowed.GetValueOrDefault(cash));
        Assert.True(allRows > 70, $"the budget should hold many rows, not {allRows}");
        Assert.Equal(1, narrowedRows);
    }

    [Fact]
    public async Task On_a_loan_only_rows_waiting_for_approval_are_read_never_an_approved_plain_row_or_a_transfer_leg_with_cash()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        var cash = await api.CreateAccount("Narrow Loan Cash", openingCents: 100000);
        var loan = await api.CreateAccount("Narrow Loan", group: "loan", openingCents: -1000000, loan: Loan);
        for (var i = 1; i <= 5; i++)
            await AddAsync(host.Services, Plain(loan, $"narrow-loan:{i}", -100 - i, needsApproval: false, state: TransactionState.Cleared));
        await AddAsync(host.Services, Plain(loan, "narrow-loan:waiting", needsApproval: true));
        await AddAsync(host.Services, Transfer(cash, "narrow-loan:repay", loan, "narrow-loan:repay-loan", state: TransactionState.Uncleared, otherNeedsApproval: false));

        var (narrowed, unnarrowed, narrowedRows, _) = await CompareAsync(host, [loan]);

        Assert.Equal(Sorted(unnarrowed), Sorted(narrowed));
        // The uncategorised repayment counts on its cash leg only (owner, 3 December 2026).
        Assert.Equal(1, narrowed.GetValueOrDefault(loan));
        Assert.Equal(1, narrowedRows);
    }

    [Fact]
    public async Task Counting_one_account_reads_none_of_another_accounts_rows()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        var mine = await api.CreateAccount("Single Cash");
        var other = await api.CreateAccount("Other Cash");
        await api.Ingest(mine, new { importId = "single:1", date = "2026-11-10", amountCents = -2500, payeeName = "Single Shop" });
        await api.Ingest(other,
            new { importId = "other:1", date = "2026-11-10", amountCents = -2500, payeeName = "Other Shop" },
            new { importId = "other:2", date = "2026-11-11", amountCents = -2600, payeeName = "Other Shop" });

        await host.WithDbAsync(async db =>
        {
            var groups = await db.Set<Account>().ToDictionaryAsync(a => a.Id, a => new AttentionAccount(a.Group, a.IsClosed));
            var read = await AccountAttention.Candidates(db, groups, [mine]).Select(t => t.AccountId).ToListAsync();
            Assert.All(read, id => Assert.Equal(mine, id));
            var account = await db.Set<Account>().SingleAsync(a => a.Id == mine);
            Assert.Equal(new[] { mine }, (await AccountAttention.ForAccountsAsync(db, [account])).Keys.ToArray());
        });
        Assert.Equal(1, (await api.Account(mine)).GetProperty("attentionCount").GetInt32());
    }
}
