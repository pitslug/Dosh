using System.Data.Common;
using System.Text.Json;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Budgeting.Api.Tests.Ingest.ImportKit;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// Each register row says whether it needs the person (<c>needsAttention</c>) and whether that is for want of a
/// category (<c>needsCategory</c>), from the server's one rule (SPEC 3, 4.4). All data is invented.
/// </summary>
public class RegisterAttentionTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static readonly object Loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };

    private static (bool Attention, bool Category) Flags(JsonElement row) =>
        (row.GetProperty("needsAttention").GetBoolean(), row.GetProperty("needsCategory").GetBoolean());

    private static (bool Attention, bool Category) Counts(JsonElement row) =>
        (row.GetProperty("countsForAttention").GetBoolean(), row.GetProperty("countsToCategorise").GetBoolean());

    private async Task<JsonElement> Row(Guid accountId, Guid id) => await _api.Transaction(accountId, id);

    private async Task<Guid> Add(ImportedRow row) => (await AddAsync(host.Services, row)).TransactionId!.Value;

    [Fact]
    public async Task Each_kind_of_row_carries_the_servers_answer()
    {
        var cash = await _api.CreateAccount("Flags Cash", openingCents: 100000);
        var savings = await _api.CreateAccount("Flags Savings");
        var food = await _api.NewCategory("Flags Food");
        var fuel = await _api.NewCategory("Flags Fuel");

        var waiting = await Add(Plain(cash, "flags:waiting", categoryId: food));
        var noCategory = await Add(Plain(cash, "flags:nocat", needsApproval: false));
        var both = await Add(Plain(cash, "flags:both"));
        var income = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-03", amountCents = 5000, isIncome = true, cleared = true })).Id();
        var split = await Add(Plain(cash, "flags:split", -3000, state: TransactionState.Cleared, needsApproval: false) with
        {
            Splits = [new SplitInput(food, -2000, null), new SplitInput(fuel, -1000, null)],
        });
        var transfer = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-04", amountCents = -5000, transferAccountId = savings })).Id();
        var opening = (await _api.Transactions(cash)).EnumerateArray().Single(t => t.GetProperty("isStartingBalance").GetBoolean()).Id();

        Assert.Equal((true, false), Flags(await Row(cash, waiting)));
        Assert.Equal((true, true), Flags(await Row(cash, noCategory)));
        Assert.Equal((true, true), Flags(await Row(cash, both)));
        Assert.Equal((false, false), Flags(await Row(cash, income)));
        Assert.Equal((false, false), Flags(await Row(cash, split)));
        Assert.Equal((false, false), Flags(await Row(cash, transfer)));
        Assert.Equal((false, false), Flags(await Row(cash, opening)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_waiting_uncategorised_transfer_between_cash_and_a_loan_asks_for_a_category_on_the_loan_leg_and_is_counted_to_categorise_once(bool fromTheCashSide)
    {
        // Imported either way, the far leg waiting for approval. The loan leg keeps asking for a category (the register shows
        // the picker and the hint), while the to-categorise figures count the transfer once, on its cash leg.
        var cash = await _api.CreateAccount($"Both Ways Cash {fromTheCashSide}");
        var loan = await _api.CreateAccount($"Both Ways Loan {fromTheCashSide}", group: "loan", openingCents: -1000000, loan: Loan);
        var tag = fromTheCashSide ? "cash" : "loan";
        await Add(fromTheCashSide
            ? Transfer(cash, $"both:{tag}", loan, $"both:{tag}-other", -30000, state: TransactionState.Uncleared)
            : Transfer(loan, $"both:{tag}", cash, $"both:{tag}-other", 30000, state: TransactionState.Uncleared));
        JsonElement Leg(JsonElement rows) => rows.EnumerateArray().Single(t => t.GetProperty("transferAccountId").ValueKind != JsonValueKind.Null);
        var loanLeg = Leg(await _api.Transactions(loan));
        var cashLeg = Leg(await _api.Transactions(cash));

        Assert.True(loanLeg.GetProperty("needsCategory").GetBoolean());
        Assert.Equal(fromTheCashSide, loanLeg.GetProperty("needsApproval").GetBoolean());
        Assert.False(loanLeg.GetProperty("countsToCategorise").GetBoolean());
        Assert.True(cashLeg.GetProperty("countsToCategorise").GetBoolean());
        // Once across both registers; a leg waiting for approval is still counted where it waits.
        Assert.Equal(1, new[] { cashLeg, loanLeg }.Count(l => l.GetProperty("countsToCategorise").GetBoolean()));
        Assert.Equal(fromTheCashSide ? 1 : 0, (await _api.Account(loan)).GetProperty("attentionCount").GetInt32());
        Assert.Equal(1, (await _api.Account(cash)).GetProperty("attentionCount").GetInt32());

        // The category given on the loan leg (a loan payment's is always the loan's payment category) lands on the cash leg,
        // and neither leg asks for one any more.
        var payment = (await _api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        await _api.Ok(_api.Patch($"/api/transactions/{loanLeg.Id()}", new { categoryId = payment }));
        Assert.False(Leg(await _api.Transactions(loan)).GetProperty("needsCategory").GetBoolean());
        Assert.False(Leg(await _api.Transactions(cash)).GetProperty("needsCategory").GetBoolean());
        Assert.Equal(fromTheCashSide ? 1 : 0, (await _api.Account(loan)).GetProperty("attentionCount").GetInt32());
        Assert.Equal(fromTheCashSide ? 0 : 1, (await _api.Account(cash)).GetProperty("attentionCount").GetInt32());
    }

    [Fact]
    public async Task The_balancing_row_on_a_card_is_not_flagged()
    {
        var card = await _api.CreateAccount("Flags Card", group: "credit", openingCents: -20000);
        await _api.Ok(_api.Post($"/api/accounts/{card}/reconcile", new { bankBalanceCents = -21000, addBalancingTransaction = true }));

        Assert.All((await _api.Transactions(card)).EnumerateArray(), r => Assert.Equal((false, false), Flags(r)));
    }

    [Fact]
    public async Task A_transfer_with_a_loan_and_no_category_is_flagged_on_both_legs_and_counted_on_its_cash_leg_only_until_it_has_one()
    {
        var cash = await _api.CreateAccount("Flags Repaying Cash");
        var loan = await _api.CreateAccount("Flags Loan", group: "loan", openingCents: -1000000, loan: Loan);
        var cashLeg = await Add(Transfer(cash, "flags:repay", loan, "flags:repay-loan", state: TransactionState.Uncleared, otherNeedsApproval: false));
        var loanLeg = (await _api.Transactions(loan)).EnumerateArray().Single(t => t.GetProperty("transferAccountId").ValueKind != JsonValueKind.Null).Id();

        // Each leg asks for the category, but the transfer is counted once, where its category sits (owner, 3 December 2026).
        Assert.Equal((true, true), Flags(await Row(cash, cashLeg)));
        Assert.Equal((true, true), Flags(await Row(loan, loanLeg)));
        Assert.Equal((true, true), Counts(await Row(cash, cashLeg)));
        Assert.Equal((false, false), Counts(await Row(loan, loanLeg)));

        var payment = (await _api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        await _api.Ok(_api.Patch($"/api/transactions/{cashLeg}", new { categoryId = payment }));

        Assert.Equal((false, false), Flags(await Row(cash, cashLeg)));
        Assert.Equal((false, false), Flags(await Row(loan, loanLeg)));
    }

    [Fact]
    public async Task An_accounts_attention_count_is_the_number_of_rows_its_register_counts_and_a_loan_leg_with_cash_is_counted_on_its_cash_leg()
    {
        var cash = await _api.CreateAccount("Tally Cash", openingCents: 100000);
        var loan = await _api.CreateAccount("Tally Loan", group: "loan", openingCents: -1000000, loan: Loan);
        var card = await _api.CreateAccount("Tally Card", group: "credit", openingCents: -20000);
        var food = await _api.NewCategory("Tally Food");
        var fuel = await _api.NewCategory("Tally Fuel");
        await Add(Plain(cash, "tally:waiting", categoryId: food));
        await Add(Plain(cash, "tally:nocat", needsApproval: false));
        await Add(Plain(cash, "tally:both"));
        await _api.CreateTransaction(new { accountId = cash, date = "2026-11-03", amountCents = 5000, isIncome = true, cleared = true });
        await Add(Plain(cash, "tally:split", -3000, needsApproval: false, state: TransactionState.Cleared) with
        {
            Splits = [new SplitInput(food, -2000, null), new SplitInput(fuel, -1000, null)],
        });
        await Add(Plain(cash, "tally:split-waiting", -3000) with { Splits = [new SplitInput(food, -3000, null)] });
        await Add(Transfer(cash, "tally:repay", loan, "tally:repay-loan", state: TransactionState.Uncleared, otherNeedsApproval: false));
        await Add(Transfer(cash, "tally:repaid", loan, "tally:repaid-loan", categoryId: food, state: TransactionState.Uncleared, otherNeedsApproval: false));

        // On the card: a categorised row, an uncategorised imported row, a transfer from cash and a balancing row.
        await _api.CreateTransaction(new { accountId = card, date = "2026-11-05", amountCents = -1000, categoryId = food, cleared = true });
        await Add(Plain(card, "tally:card-nocat", needsApproval: false));
        await _api.CreateTransaction(new { accountId = cash, date = "2026-11-06", amountCents = -5000, transferAccountId = card });
        await _api.Ok(_api.Post($"/api/accounts/{card}/reconcile", new { bankBalanceCents = -21500, addBalancingTransaction = true }));
        Assert.Contains((await _api.Transactions(card)).EnumerateArray(), r => r.Str("memo") == "Balancing transaction");

        foreach (var id in new[] { cash, loan, card })
        {
            var counted = (await _api.Transactions(id)).EnumerateArray().Count(t => t.GetProperty("countsForAttention").GetBoolean());
            Assert.Equal(counted, (await _api.Account(id)).GetProperty("attentionCount").GetInt32());
        }
        // The uncategorised repayment is flagged on both legs and counted once, on its cash leg (owner, 3 December 2026).
        Assert.Equal(1, (await _api.Transactions(loan)).EnumerateArray().Count(t => t.GetProperty("needsCategory").GetBoolean()));
        Assert.Equal(0, (await _api.Account(loan)).GetProperty("attentionCount").GetInt32());
        Assert.Equal(5, (await _api.Account(cash)).GetProperty("attentionCount").GetInt32());
        Assert.Equal(1, (await _api.Account(card)).GetProperty("attentionCount").GetInt32());
    }
}

/// <summary>A register with more transfers in it is read in no more queries than one with a single transfer.</summary>
public class RegisterAttentionQueryCostTests
{
    private sealed class CommandCounter : DbCommandInterceptor
    {
        public bool Counting { get; set; }
        public int Count { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Counting) Count++;
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Reading_a_register_with_several_transfers_issues_no_more_queries_than_with_one()
    {
        var counter = new CommandCounter();
        using var host = new TestHost();
        host.Interceptors.Add(counter);
        var api = new TestApi(host.CreateClient());
        var loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };

        async Task<int> CommandsFor(Guid accountId)
        {
            counter.Count = 0;
            counter.Counting = true;
            var rows = await api.Transactions(accountId);
            counter.Counting = false;
            // Every transfer here is cash to a loan with no category, so each one is flagged.
            var transfers = rows.EnumerateArray().Where(r => r.GetProperty("transferAccountId").ValueKind != JsonValueKind.Null).ToList();
            Assert.NotEmpty(transfers);
            Assert.All(transfers, r => Assert.True(r.GetProperty("needsAttention").GetBoolean()));
            return counter.Count;
        }

        var one = await api.CreateAccount("Cost One Cash");
        var five = await api.CreateAccount("Cost Five Cash");
        for (var n = 1; n <= 5; n++)
        {
            var target = await api.CreateAccount($"Cost Loan {n}", group: "loan", openingCents: -100000, loan: loan);
            if (n == 1) await AddAsync(host.Services, Transfer(one, $"cost:one:{n}", target, $"cost:one-loan:{n}", state: TransactionState.Uncleared));
            await AddAsync(host.Services, Transfer(five, $"cost:five:{n}", target, $"cost:five-loan:{n}", state: TransactionState.Uncleared));
        }

        Assert.Equal(await CommandsFor(one), await CommandsFor(five));
    }
}
