using Budgeting.Api.Accounts;
using Budgeting.Api.Assistant;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Accounts;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Budgeting.Api.Tests.Assistant.AssistantKit;

namespace Budgeting.Api.Tests.Assistant;

/// <summary>
/// What a request on an assistant's key may save once its tool has asked (docs/SPEC.md 4.42, "What such a request can save"): the save
/// override lets through only that list, once, and throws on anything else. All names and figures are invented.
/// </summary>
public class AssistantChangeGuardTests
{
    private const string ReadOnlyWords = "This request may only read the budget.";

    private sealed record World(TestHost Host, AssistantKey Key, Guid Account, Guid Other, Guid Food, Guid Row, Guid Cleared);

    private static async Task<World> ArrangeAsync(TestHost host)
    {
        var api = new TestApi(host.CreateClient());
        var account = await api.CreateAccount(BudgetKit.Name("Everyday"));
        var other = await api.CreateAccount(BudgetKit.Name("Saver"));
        var food = await api.NewCategory(BudgetKit.Name("Groceries"));
        var row = (await ImportKit.AddAsync(host.Services, ImportKit.Plain(account, "bank-feed:" + Guid.NewGuid().ToString("N"), payeeName: BudgetKit.Name("Invented Deli"))))
            .TransactionId!.Value;
        var cleared = (await ImportKit.AddAsync(host.Services, ImportKit.Plain(account, "bank-feed:" + Guid.NewGuid().ToString("N"), -900, food, TransactionState.Cleared, false)))
            .TransactionId!.Value;
        await host.WithDbAsync(async db =>
        {
            var stored = await db.Set<Transaction>().SingleAsync(t => t.Id == row);
            (await db.Set<Payee>().SingleAsync(p => p.Id == stored.PayeeId)).IsProvisional = true;
            await db.SaveChangesAsync();
        });
        var (_, admin) = await AdminAsync(host);
        await OkAsync(MakeAsync(admin, new { includePayees = true, mayChange = true, currentPassword = Password }));
        AssistantKey? key = null;
        await host.WithDbAsync(async db => key = await db.Set<AssistantKey>().AsNoTracking().SingleAsync(k => k.BudgetId == TestHost.DefaultBudgetId));
        return new World(host, key!, account, other, food, row, cleared);
    }

    /// <summary>A request on the key, as <c>/mcp</c> sets one up; <paramref name="allow"/> as the tools ask once their arguments are read.</summary>
    private static async Task InRequestAsync(World w, Func<AppDbContext, Task> act, bool allow = true, AssistantKey? key = null)
    {
        await using var scope = w.Host.Services.CreateAsyncScope();
        var current = scope.ServiceProvider.GetRequiredService<CurrentBudget>();
        current.SetReadOnly(w.Key.BudgetId);
        if (allow) current.AllowAssistantChanges(w.Key.KeyId);
        await act(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// <summary>What a tool does: the row categorised and approved, a mark, and the holds.</summary>
    private static async Task<Transaction> ApproveAsync(AppDbContext db, World w, AssistantKey? key = null)
    {
        var row = await db.Set<Transaction>().SingleAsync(t => t.Id == w.Row);
        var category = await db.Set<Category>().SingleAsync(c => c.Id == w.Food);
        var account = await db.Set<Account>().SingleAsync(a => a.Id == w.Account);
        row.CategoryId = w.Food;
        row.State = TransactionState.Cleared;
        row.NeedsApproval = false;
        db.Add(AssistantMark.For(row, gaveCategory: true, approved: true, new DateOnly(2026, 11, 20)));
        CategoryRules.HoldAsLeaf(db, category);
        Account.HoldKind(db, account);
        AssistantChangeGuard.HoldKey(db, key ?? w.Key);
        return row;
    }

    private static async Task AssertRefusedAsync(World w, string name, Func<AppDbContext, Task> change, string words = AssistantChangeGuard.Refusal, bool allow = true)
    {
        var before = await ViewOnlyTests.RowsAsync(w.Host);
        var thrown = await Record.ExceptionAsync(() => InRequestAsync(w, async db =>
        {
            await change(db);
            await db.SaveChangesAsync();
        }, allow));
        Assert.True(thrown is InvalidOperationException && thrown.Message == words, $"{name}: {thrown}");
        Assert.Equal(before, await ViewOnlyTests.RowsAsync(w.Host));
    }

    [Fact]
    public async Task A_waiting_rows_category_and_approval_its_mark_and_the_holds_are_saved()
    {
        using var host = new TestHost();
        var w = await ArrangeAsync(host);
        await InRequestAsync(w, async db =>
        {
            await ApproveAsync(db, w);
            await db.SaveChangesAsync();
        });
        await host.WithDbAsync(async db =>
        {
            var row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == w.Row);
            Assert.Equal((w.Food, TransactionState.Cleared, false), (row.CategoryId, row.State, row.NeedsApproval));
            Assert.True((await db.Set<Payee>().AsNoTracking().SingleAsync(p => p.Id == row.PayeeId)).IsProvisional);
            Assert.True(await db.Set<AssistantMark>().AnyAsync(m => m.TransactionId == w.Row));
        });
    }

    [Fact]
    public async Task Every_other_change_to_a_transaction_is_refused()
    {
        using var host = new TestHost();
        var w = await ArrangeAsync(host);
        var changes = new (string Name, Func<AppDbContext, Task> Change)[]
        {
            ("memo", async db => (await ApproveAsync(db, w)).Memo = "Changed"),
            ("date", async db => (await ApproveAsync(db, w)).Date = new DateOnly(2026, 11, 1)),
            ("amount", async db => (await ApproveAsync(db, w)).AmountCents = -1),
            ("payee", async db => (await ApproveAsync(db, w)).PayeeId = null),
            ("account", async db => (await ApproveAsync(db, w)).AccountId = w.Other),
            ("import id", async db => (await ApproveAsync(db, w)).ImportId = "bank-feed:else"),
            ("transfer", async db => (await ApproveAsync(db, w)).TransferAccountId = w.Other),
            ("starting balance", async db => (await ApproveAsync(db, w)).IsStartingBalance = true),
            ("reconciled", async db => (await ApproveAsync(db, w)).State = TransactionState.Reconciled),
            ("cleared and still waiting", async db => (await ApproveAsync(db, w)).NeedsApproval = true),
            ("approved and uncleared", async db => (await ApproveAsync(db, w)).State = TransactionState.Uncleared),
            ("a row not waiting", async db =>
            {
                await ApproveAsync(db, w);
                (await db.Set<Transaction>().SingleAsync(t => t.Id == w.Cleared)).CategoryId = null;
            }),
            ("a row added", async db =>
            {
                await ApproveAsync(db, w);
                db.Add(new Transaction { AccountId = w.Account, Date = new DateOnly(2026, 11, 2), AmountCents = -100, CreatedAt = Timestamps.ToMicroseconds(DateTimeOffset.UtcNow) });
            }),
            ("a row removed", async db =>
            {
                await ApproveAsync(db, w);
                db.Remove(await db.Set<Transaction>().SingleAsync(t => t.Id == w.Cleared));
            }),
        };
        foreach (var (name, change) in changes) await AssertRefusedAsync(w, name, change);
    }

    [Fact]
    public async Task Every_other_kind_of_row_and_a_mark_removed_are_refused()
    {
        using var host = new TestHost();
        var w = await ArrangeAsync(host);
        await InRequestAsync(w, async db =>
        {
            await ApproveAsync(db, w);
            await db.SaveChangesAsync();
        });
        var changes = new (string Name, Func<AppDbContext, Task> Change)[]
        {
            ("a category renamed", async db =>
            {
                await ApproveAsync(db, w);
                (await db.Set<Category>().SingleAsync(c => c.Id == w.Food)).Name = "Renamed";
            }),
            ("a category's line items version raised", async db =>
            {
                await ApproveAsync(db, w);
                (await db.Set<Category>().SingleAsync(c => c.Id == w.Food)).ItemsVersion++;
            }),
            ("an account renamed", async db =>
            {
                await ApproveAsync(db, w);
                (await db.Set<Account>().SingleAsync(a => a.Id == w.Account)).Name = "Renamed";
            }),
            ("an account closed", async db =>
            {
                await ApproveAsync(db, w);
                (await db.Set<Account>().SingleAsync(a => a.Id == w.Other)).IsClosed = true;
            }),
            ("a payee made a payment", async db =>
            {
                var row = await ApproveAsync(db, w);
                (await db.Set<Payee>().SingleAsync(p => p.Id == row.PayeeId)).PaymentAccountId = w.Other;
            }),
            ("a payee confirmed", async db =>
            {
                var row = await ApproveAsync(db, w);
                ProvisionalPayees.Confirm(await db.Set<Payee>().SingleAsync(p => p.Id == row.PayeeId));
            }),
            ("a payee made provisional", async db =>
            {
                await ApproveAsync(db, w);
                var cleared = await db.Set<Transaction>().SingleAsync(t => t.Id == w.Cleared);
                (await db.Set<Payee>().SingleAsync(p => p.Id == cleared.PayeeId)).IsProvisional = true;
            }),
            ("a payee rule added", async db =>
            {
                var row = await ApproveAsync(db, w);
                db.Add(new PayeeRule { Kind = PayeeRuleKind.Equals, Text = "Deli", NormalisedText = "deli", PayeeId = row.PayeeId!.Value, CreatedAt = Timestamps.ToMicroseconds(DateTimeOffset.UtcNow) });
            }),
            ("a bank match added", async db =>
            {
                await ApproveAsync(db, w);
                db.Add(new BankMatch { TransactionId = w.Cleared, TypedDate = new DateOnly(2026, 11, 9), BankDate = new DateOnly(2026, 11, 10), BankAmountCents = -900 });
            }),
            ("a mark removed", async db =>
            {
                var mark = await db.Set<AssistantMark>().SingleAsync(m => m.TransactionId == w.Row);
                AssistantChangeGuard.HoldKey(db, w.Key);
                db.Remove(mark);
            }),
            ("the key's permission changed", async db =>
            {
                var mark = await db.Set<AssistantMark>().SingleAsync(m => m.TransactionId == w.Row);
                mark.GaveCategory = false;
                var held = new AssistantKey
                {
                    BudgetId = w.Key.BudgetId, KeyId = w.Key.KeyId, KeyHash = w.Key.KeyHash, IncludePayees = true, MayChange = true, CreatedByUserId = w.Key.CreatedByUserId,
                    CreatorEpoch = w.Key.CreatorEpoch, MadeOn = w.Key.MadeOn,
                };
                AssistantChangeGuard.HoldKey(db, held);
                held.MayChange = false;
            }),
            ("the key held at another key id", async db =>
            {
                var mark = await db.Set<AssistantMark>().SingleAsync(m => m.TransactionId == w.Row);
                mark.GaveCategory = false;
                AssistantChangeGuard.HoldKey(db, new AssistantKey
                {
                    BudgetId = w.Key.BudgetId, KeyId = Guid.NewGuid(), KeyHash = w.Key.KeyHash, IncludePayees = true, MayChange = true, CreatedByUserId = w.Key.CreatedByUserId,
                    CreatorEpoch = w.Key.CreatorEpoch, MadeOn = w.Key.MadeOn,
                });
            }),
            ("a change without the key's hold", async db =>
            {
                var mark = await db.Set<AssistantMark>().SingleAsync(m => m.TransactionId == w.Row);
                mark.GaveCategory = false;
            }),
        };
        foreach (var (name, change) in changes) await AssertRefusedAsync(w, name, change);
    }

    [Fact]
    public async Task The_allowance_is_good_for_one_save_and_is_asked_for_once()
    {
        using var host = new TestHost();
        var w = await ArrangeAsync(host);
        Exception? second = null, again = null;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var current = scope.ServiceProvider.GetRequiredService<CurrentBudget>();
            current.SetReadOnly(w.Key.BudgetId);
            current.AllowAssistantChanges(w.Key.KeyId);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await ApproveAsync(db, w);
            await db.SaveChangesAsync();
            (await db.Set<AssistantMark>().SingleAsync(m => m.TransactionId == w.Row)).GaveCategory = false;
            second = await Record.ExceptionAsync(() => db.SaveChangesAsync());
            try
            {
                current.AllowAssistantChanges(w.Key.KeyId);
            }
            catch (InvalidOperationException e)
            {
                again = e;
            }
        }
        Assert.Equal(ReadOnlyWords, second?.Message);
        Assert.IsType<InvalidOperationException>(again);

        // Without the allowance, a request on the key stays read only.
        await AssertRefusedAsync(w, "not allowed", async db => await ApproveAsync(db, w), ReadOnlyWords, allow: false);
    }
    [Fact]
    public async Task A_split_line_a_transfer_leg_and_a_row_not_from_the_bank_are_refused_however_little_changes()
    {
        using var host = new TestHost();
        var w = await ArrangeAsync(host);
        var at = Timestamps.ToMicroseconds(DateTimeOffset.UtcNow);
        Transaction Waiting(Action<Transaction> shape)
        {
            var row = new Transaction
            {
                AccountId = w.Account, Date = new DateOnly(2026, 11, 10), AmountCents = -700, State = TransactionState.Uncleared, NeedsApproval = true, CreatedAt = at,
                ImportId = "bank-feed:" + Guid.NewGuid().ToString("N"),
            };
            shape(row);
            return row;
        }
        var line = Waiting(t => (t.SplitParentId, t.ImportId) = (w.Row, null));
        var leg = Waiting(t => (t.TransferAccountId, t.TransferPairId) = (w.Other, Guid.NewGuid()));
        var paired = Waiting(t => t.TransferPairId = Guid.NewGuid());
        var typed = Waiting(t => t.ImportId = null);
        var imported = Waiting(t => t.ImportId = "ynab:" + Guid.NewGuid().ToString("N"));
        await host.WithDbAsync(async db =>
        {
            db.AddRange(line, leg, paired, typed, imported);
            await db.SaveChangesAsync();
        });
        foreach (var (name, id) in new[] { ("a split line", line.Id), ("a transfer leg", leg.Id), ("a row with a pair id", paired.Id), ("a typed row", typed.Id), ("an imported row", imported.Id) })
            await AssertRefusedAsync(w, name, async db =>
            {
                await ApproveAsync(db, w);
                (await db.Set<Transaction>().SingleAsync(t => t.Id == id)).CategoryId = w.Food;
            });
    }
}
