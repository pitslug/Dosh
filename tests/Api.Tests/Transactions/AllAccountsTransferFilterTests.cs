using System.Text.Json;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// All accounts (<c>GET /transactions</c>, docs/SPEC.md 4.4): how a transfer's budget effect meets the filters. The word
/// <c>income</c> on a transfer whose effect is income, the closed-cash-leg rule for a card payment, and
/// <c>transfers=hide</c> beside <c>attention=true</c> and <c>category=none</c>. Every test works in a budget of its own,
/// because the list and its totals are budget-wide. All names and figures are invented.
/// </summary>
public class AllAccountsTransferFilterTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _admin = new(host.CreateClient());

    private static readonly object Loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };

    private async Task<TestApi> NewBudget() => _admin.ForBudget(await BudgetKit.CreateBudgetAsync(_admin.Client, BudgetKit.Name("Transfer filters")));

    private static async Task<JsonElement> List(TestApi api, string query = "") => await api.Get("/api/transactions" + query);

    private static List<Guid> Ids(JsonElement list) => list.GetProperty("transactions").EnumerateArray().Select(t => t.Id()).ToList();

    private static async Task<Guid> OtherLeg(TestApi api, Guid account) =>
        (await api.Transactions(account)).EnumerateArray().Single(t => t.GetProperty("transferAccountId").ValueKind != JsonValueKind.Null).Id();

    [Fact]
    public async Task The_word_income_finds_a_sale_transfer_once_on_its_cash_leg_and_on_the_tracking_leg_once_the_cash_account_is_closed()
    {
        var api = await NewBudget();
        var food = await api.NewCategory("Sale Food");
        var cash = await api.CreateAccount("Sale Cash");
        var car = await api.CreateAccount("Sale Car", group: "tracking", openingCents: 800000, trackingKind: "other");
        var cashLeg = (await api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = 800000, transferAccountId = car, isIncome = true })).Id();
        var carLeg = await OtherLeg(api, car);
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-06", amountCents = -800000, categoryId = food, payeeName = "Sale Spend" });

        // Both open: the transfer's income is matched once, on the cash leg; the tracking leg shows the same effect but is
        // not matched.
        var open = await List(api, "?category=income");
        Assert.Equal([cashLeg], Ids(open));
        Assert.Equal((0L, 800000L), (open.Cents("outCents"), open.Cents("inCents")));

        await api.Ok(api.Post($"/api/accounts/{cash}/close", null));

        // The cash leg's account is closed, so its row is left out: the tracking leg, whose effect is income, is found, and
        // it adds what the effect adds, the cash leg's amount: 8,000.00 in, as before the close, not the tracking leg's out.
        var closed = await List(api, "?category=income");
        Assert.Equal([carLeg], Ids(closed));
        Assert.Equal(1, closed.GetProperty("totalCount").GetInt32());
        Assert.Equal((0L, 800000L), (closed.Cents("outCents"), closed.Cents("inCents")));
    }

    [Fact]
    public async Task A_card_payment_whose_cash_account_is_closed_is_found_by_its_payment_category_on_the_card_leg()
    {
        var api = await NewBudget();
        var cash = await api.CreateAccount("Paying Cash");
        var card = await api.CreateAccount("Paid Card", group: "credit");
        var paymentCategory = (await api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-03", amountCents = 6000, payeeName = "Pay Day", isIncome = true });
        var cashLeg = (await api.CreateTransaction(new { accountId = cash, date = "2026-11-04", amountCents = -6000, transferAccountId = card })).Id();
        var cardLeg = await OtherLeg(api, card);

        Assert.Equal([cashLeg], Ids(await List(api, $"?category={paymentCategory}")));

        await api.Ok(api.Post($"/api/accounts/{cash}/close", null));

        // Found on the card leg, it adds the payment's own sign: 60.00 out, as on the cash leg before the close.
        var list = await List(api, $"?category={paymentCategory}");
        Assert.Equal([cardLeg], Ids(list));
        Assert.Equal((6000L, 0L), (list.Cents("outCents"), list.Cents("inCents")));
    }

    [Fact]
    public async Task Hiding_transfers_beside_attention_leaves_out_a_transfer_leg_that_needs_attention()
    {
        var api = await NewBudget();
        var cash = await api.CreateAccount("Attend Cash");
        var savings = await api.CreateAccount("Attend Savings");
        var plain = (await ImportKit.AddAsync(host.Services, ImportKit.Plain(cash, "attend-plain"), budgetId: api.BudgetId)).TransactionId!.Value;
        var transfer = await ImportKit.AddAsync(host.Services,
            ImportKit.Transfer(cash, "attend-out", savings, "attend-in", -20000, state: TransactionState.Uncleared) with { NeedsApproval = true },
            budgetId: api.BudgetId);
        var waitingLeg = transfer.TransactionId!.Value;

        // Without hide the waiting transfer leg needs attention, so it is listed: the hide below is what leaves it out.
        Assert.Contains(waitingLeg, Ids(await List(api, "?attention=true")));
        Assert.Contains(plain, Ids(await List(api, "?attention=true")));

        var hidden = await List(api, "?attention=true&transfers=hide");

        Assert.Equal([plain], Ids(hidden));
        Assert.Equal(1, hidden.GetProperty("totalCount").GetInt32());
        Assert.Equal((2500L, 0L), (hidden.Cents("outCents"), hidden.Cents("inCents")));
    }

    [Fact]
    public async Task Hiding_transfers_beside_no_category_leaves_out_a_transfer_that_needs_a_category()
    {
        var api = await NewBudget();
        var cash = await api.CreateAccount("Bare Cash");
        var loan = await api.CreateAccount("Bare Loan", group: "loan", openingCents: -500000, loan: Loan);
        var plain = (await ImportKit.AddAsync(host.Services, ImportKit.Plain(cash, "bare-plain", -1500), budgetId: api.BudgetId)).TransactionId!.Value;
        var repayment = await ImportKit.AddAsync(host.Services, ImportKit.Transfer(cash, "bare-out", loan, "bare-in", -30000, state: TransactionState.Uncleared), budgetId: api.BudgetId);
        var cashLeg = repayment.TransactionId!.Value;

        // A transfer between cash and a loan with no category needs one, so it is listed without hide.
        var shown = Ids(await List(api, "?category=none"));
        Assert.Contains(cashLeg, shown);
        Assert.Contains(plain, shown);

        var hidden = await List(api, "?category=none&transfers=hide");

        Assert.Equal([plain], Ids(hidden));
        Assert.Equal((1500L, 0L), (hidden.Cents("outCents"), hidden.Cents("inCents")));
    }
}
