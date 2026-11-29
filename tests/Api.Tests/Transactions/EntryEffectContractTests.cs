using System.Net;
using System.Text.Json;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// The budget engine throws on the rows SPEC 2.4's effect table calls invalid, and one such row would stop
/// every budget calculation. These tests prove that no write path can save one:
/// a card entry marked as income; a transfer between a card and a loan or tracking account; card spending
/// categorised to a payment category.
/// </summary>
public class EntryEffectContractTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static readonly object SampleLoan = new { rateBasisPoints = 600, repaymentCents = 50000, frequency = "monthly", nextDue = "2026-12-01" };

    private Task<Guid> Card(string name) => _api.CreateAccount(name, group: "credit");
    private Task<Guid> Loan(string name) => _api.CreateAccount(name, group: "loan", openingCents: -100000, loan: SampleLoan);
    private Task<Guid> Tracking(string name) => _api.CreateAccount(name, group: "tracking", trackingKind: "investment", openingCents: 100000);
    private async Task<Guid> PaymentCategoryOf(Guid account) => (await _api.Account(account)).GetProperty("paymentCategoryId").GetGuid();

    private static async Task Refused(HttpResponseMessage response) => await TestApi.Problem(response, HttpStatusCode.BadRequest);

    // Invalid row: CreditCard | IsIncome

    [Fact]
    public async Task Card_income_is_refused_on_create()
    {
        var card = await Card("Income Create Card");
        await Refused(await _api.Post("/api/transactions", new { accountId = card, date = "2026-11-05", amountCents = 100, isIncome = true }));
    }

    [Fact]
    public async Task Card_income_is_refused_on_patch()
    {
        var card = await Card("Income Patch Card");
        var row = await _api.CreateTransaction(new { accountId = card, date = "2026-11-05", amountCents = 100, categoryId = await _api.Spending() });
        await Refused(await _api.Patch($"/api/transactions/{row.Id()}", new { isIncome = true }));
    }

    [Fact]
    public async Task Card_income_is_refused_when_a_cash_row_moves_onto_a_card()
    {
        var cash = await _api.CreateAccount("Income Move Cash");
        var card = await Card("Income Move Card");
        var row = await _api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = 100, isIncome = true });
        await Refused(await _api.Patch($"/api/transactions/{row.Id()}", new { accountId = card }));
    }

    [Fact]
    public async Task Income_on_a_cash_to_card_transfer_is_refused()
    {
        var cash = await _api.CreateAccount("Income Transfer Cash");
        var card = await Card("Income Transfer Card");
        await Refused(await _api.Post("/api/transactions", new { accountId = card, date = "2026-11-05", amountCents = 100, transferAccountId = cash, isIncome = true }));
    }

    // Invalid row: CreditCard | transfer to or from Loan or Tracking

    [Fact]
    public async Task Card_to_loan_transfer_is_refused_from_either_side()
    {
        var card = await Card("Loan Transfer Card");
        var loan = await Loan("Card Transfer Loan");
        await Refused(await _api.Post("/api/transactions", new { accountId = card, date = "2026-11-05", amountCents = -100, transferAccountId = loan }));
        await Refused(await _api.Post("/api/transactions", new { accountId = loan, date = "2026-11-05", amountCents = 100, transferAccountId = card }));
    }

    [Fact]
    public async Task Card_to_tracking_transfer_is_refused_from_either_side()
    {
        var card = await Card("Tracking Transfer Card");
        var tracking = await Tracking("Card Transfer Shares");
        await Refused(await _api.Post("/api/transactions", new { accountId = card, date = "2026-11-05", amountCents = -100, transferAccountId = tracking }));
        await Refused(await _api.Post("/api/transactions", new { accountId = tracking, date = "2026-11-05", amountCents = 100, transferAccountId = card }));
    }

    [Fact]
    public async Task Patch_cannot_turn_a_card_row_into_a_transfer_with_a_loan()
    {
        var card = await Card("Patch Transfer Card");
        var loan = await Loan("Patch Transfer Loan");
        var row = await _api.CreateTransaction(new { accountId = card, date = "2026-11-05", amountCents = -100, categoryId = await _api.Spending() });
        await Refused(await _api.Patch($"/api/transactions/{row.Id()}", new { transferAccountId = loan }));
    }

    [Fact]
    public async Task Patch_cannot_move_the_cash_leg_of_a_loan_transfer_onto_a_card()
    {
        var cash = await _api.CreateAccount("Move Leg Cash");
        var card = await Card("Move Leg Card");
        var loan = await Loan("Move Leg Loan");
        var row = await _api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -100, transferAccountId = loan, categoryId = await _api.Spending() });
        await Refused(await _api.Patch($"/api/transactions/{row.Id()}", new { accountId = card }));
    }

    [Fact]
    public async Task Patch_cannot_retarget_a_cash_to_card_transfer_onto_a_loan()
    {
        var card = await Card("Retarget Card");
        var cash = await _api.CreateAccount("Retarget Cash");
        var loan = await Loan("Retarget Loan");
        var row = await _api.CreateTransaction(new { accountId = card, date = "2026-11-05", amountCents = 100, transferAccountId = cash });
        await Refused(await _api.Patch($"/api/transactions/{row.Id()}", new { transferAccountId = loan }));
    }

    // Invalid row: CreditCard | has a category that is not Normal

    [Fact]
    public async Task Card_spending_on_a_payment_category_is_refused_on_create()
    {
        var card = await Card("Payment Create Card");
        var payment = await PaymentCategoryOf(card);
        await Refused(await _api.Post("/api/transactions", new { accountId = card, date = "2026-11-05", amountCents = -100, categoryId = payment }));
    }

    [Fact]
    public async Task Card_spending_on_another_accounts_loan_payment_category_is_refused()
    {
        var card = await Card("Loan Payment Card");
        var loanPayment = await PaymentCategoryOf(await Loan("Payment Category Loan"));
        await Refused(await _api.Post("/api/transactions", new { accountId = card, date = "2026-11-05", amountCents = -100, categoryId = loanPayment }));
    }

    [Fact]
    public async Task Card_spending_on_a_payment_category_is_refused_on_patch()
    {
        var card = await Card("Payment Patch Card");
        var payment = await PaymentCategoryOf(card);
        var row = await _api.CreateTransaction(new { accountId = card, date = "2026-11-05", amountCents = -100, categoryId = await _api.Spending() });
        await Refused(await _api.Patch($"/api/transactions/{row.Id()}", new { categoryId = payment }));
    }

    [Fact]
    public async Task Card_spending_on_a_payment_category_is_refused_when_a_cash_row_moves_onto_the_card()
    {
        var cash = await _api.CreateAccount("Payment Move Cash");
        var card = await Card("Payment Move Card");
        var payment = await PaymentCategoryOf(card);
        // On a cash account a payment category is valid cash activity; on the card it is not.
        var row = await _api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -100, categoryId = payment });
        await Refused(await _api.Patch($"/api/transactions/{row.Id()}", new { accountId = card }));
    }

    [Fact]
    public async Task Card_split_line_on_a_payment_category_is_refused()
    {
        var card = await Card("Payment Split Card");
        var payment = await PaymentCategoryOf(card);
        var normal = await _api.NewCategory("Payment split normal");
        await Refused(await _api.Post("/api/transactions", new
        {
            accountId = card, date = "2026-11-05", amountCents = -300,
            splits = new[] { new { categoryId = normal, amountCents = -100 }, new { categoryId = payment, amountCents = -200 } },
        }));
    }

    [Fact]
    public async Task Bulk_set_category_refuses_a_payment_category_on_card_spending()
    {
        var card = await Card("Payment Bulk Card");
        var payment = await PaymentCategoryOf(card);
        var row = await _api.CreateTransaction(new { accountId = card, date = "2026-11-05", amountCents = -100, categoryId = await _api.Spending() });

        await Refused(await _api.Post("/api/transactions/bulk", new { ids = new[] { row.Id() }, action = "setCategory", categoryId = payment }));
        Assert.Equal(await _api.Spending(), (await _api.Transaction(card, row.Id())).GetProperty("categoryId").GetGuid());
    }

    [Fact]
    public async Task Ingest_does_not_give_card_spending_a_payees_payment_category()
    {
        var cash = await _api.CreateAccount("Payment Ingest Cash");
        var card = await Card("Payment Ingest Card");
        var payment = await PaymentCategoryOf(card);
        await _api.CreateTransaction(new { accountId = cash, date = "2026-11-01", amountCents = -100, payeeName = "Card Repayment Desk", categoryId = payment });

        var result = await _api.Ingest(card, new { importId = "contract:1", date = "2026-11-05", amountCents = -100, payeeName = "Card Repayment Desk" });

        var row = await _api.Transaction(card, result.GetProperty("results")[0].GetProperty("transactionId").GetGuid());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("categoryId").ValueKind);
    }
}
