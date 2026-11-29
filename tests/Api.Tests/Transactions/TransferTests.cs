using System.Net;
using System.Text.Json;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

public class TransferTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private async Task<List<Transaction>> Legs(Guid pairOf)
    {
        var legs = new List<Transaction>();
        await host.WithDbAsync(async db =>
        {
            var row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == pairOf);
            legs = await db.Set<Transaction>().AsNoTracking().Where(t => t.TransferPairId == row.TransferPairId).ToListAsync();
        });
        return legs;
    }

    [Fact]
    public async Task Transfer_creates_two_mirrored_rows_sharing_a_pair_id()
    {
        var from = await _api.CreateAccount("Transfer From", openingCents: 100000);
        var to = await _api.CreateAccount("Transfer To");

        var row = await _api.CreateTransaction(new { accountId = from, date = "2026-11-08", amountCents = -25000, transferAccountId = to, cleared = true });

        Assert.Equal(to, row.GetProperty("transferAccountId").GetGuid());
        var legs = await Legs(row.Id());
        Assert.Equal(2, legs.Count);
        var other = legs.Single(l => l.Id != row.Id());
        Assert.Equal(to, other.AccountId);
        Assert.Equal(from, other.TransferAccountId);
        Assert.Equal(25000, other.AmountCents);
        Assert.Equal(TransactionState.Uncleared, other.State);
        Assert.Equal(75000, (await _api.Account(from)).Cents("balanceCents"));
        Assert.Equal(25000, (await _api.Account(to)).Cents("balanceCents"));
    }

    [Fact]
    public async Task Editing_one_leg_edits_the_other()
    {
        var from = await _api.CreateAccount("Edit From");
        var to = await _api.CreateAccount("Edit To");
        var row = await _api.CreateTransaction(new { accountId = from, date = "2026-11-08", amountCents = -25000, transferAccountId = to });
        var otherId = (await Legs(row.Id())).Single(l => l.Id != row.Id()).Id;

        // Edit through the other leg: both legs follow.
        await _api.Ok(_api.Patch($"/api/transactions/{otherId}", new { amountCents = 30000, date = "2026-11-09" }));

        var legs = await Legs(row.Id());
        Assert.Equal(-30000, legs.Single(l => l.Id == row.Id()).AmountCents);
        Assert.All(legs, l => Assert.Equal(new DateOnly(2026, 11, 9), l.Date));
    }

    [Fact]
    public async Task Changing_the_other_account_moves_the_other_leg()
    {
        var from = await _api.CreateAccount("Move From");
        var first = await _api.CreateAccount("Move First");
        var second = await _api.CreateAccount("Move Second");
        var row = await _api.CreateTransaction(new { accountId = from, date = "2026-11-08", amountCents = -500, transferAccountId = first });

        await _api.Ok(_api.Patch($"/api/transactions/{row.Id()}", new { transferAccountId = second }));

        Assert.Equal(0, (await _api.Account(first)).Cents("balanceCents"));
        Assert.Equal(500, (await _api.Account(second)).Cents("balanceCents"));
        Assert.Equal(2, (await Legs(row.Id())).Count);
    }

    [Fact]
    public async Task Removing_the_transfer_account_turns_it_back_into_a_plain_row()
    {
        var from = await _api.CreateAccount("Untransfer From");
        var to = await _api.CreateAccount("Untransfer To");
        var row = await _api.CreateTransaction(new { accountId = from, date = "2026-11-08", amountCents = -500, transferAccountId = to });

        var plain = await _api.Ok(_api.Send(HttpMethod.Patch, $"/api/transactions/{row.Id()}", "{\"transferAccountId\":null}"));

        Assert.Equal(JsonValueKind.Null, plain.GetProperty("transferAccountId").ValueKind);
        Assert.Equal(0, (await _api.Transactions(to)).GetArrayLength());
    }

    [Fact]
    public async Task Deleting_one_leg_deletes_both()
    {
        var from = await _api.CreateAccount("Delete From");
        var to = await _api.CreateAccount("Delete To");
        var row = await _api.CreateTransaction(new { accountId = from, date = "2026-11-08", amountCents = -500, transferAccountId = to });

        Assert.Equal(HttpStatusCode.NoContent, (await _api.Client.DeleteAsync($"/api/transactions/{row.Id()}")).StatusCode);

        Assert.Equal(0, (await _api.Transactions(from)).GetArrayLength());
        Assert.Equal(0, (await _api.Transactions(to)).GetArrayLength());
    }

    [Fact]
    public async Task Transfer_whose_other_leg_is_reconciled_cannot_be_edited_or_deleted_and_nothing_changes()
    {
        var from = await _api.CreateAccount("Locked From");
        var to = await _api.CreateAccount("Locked To");
        var row = await _api.CreateTransaction(new { accountId = from, date = "2026-11-08", amountCents = -500, transferAccountId = to });
        var otherId = (await Legs(row.Id())).Single(l => l.Id != row.Id()).Id;
        await _api.Ok(_api.Patch($"/api/transactions/{otherId}", new { cleared = true }));
        await _api.Ok(_api.Post($"/api/accounts/{to}/reconcile", new { bankBalanceCents = 500, addBalancingTransaction = false }));

        await TestApi.Problem(await _api.Patch($"/api/transactions/{row.Id()}", new { amountCents = -900 }), HttpStatusCode.Conflict);
        await TestApi.Problem(await _api.Client.DeleteAsync($"/api/transactions/{row.Id()}"), HttpStatusCode.Conflict);

        var legs = await Legs(row.Id());
        Assert.Equal(new long[] { -500, 500 }, legs.OrderBy(l => l.AmountCents).Select(l => l.AmountCents));

        // A change that does not touch the shared fields is still allowed on the open leg.
        var memo = await _api.Ok(_api.Patch($"/api/transactions/{row.Id()}", new { memo = "To savings" }));
        Assert.Equal("To savings", memo.Str("memo"));
    }

    [Fact]
    public async Task Transfer_between_cash_accounts_takes_no_category()
    {
        var from = await _api.CreateAccount("Category From");
        var to = await _api.CreateAccount("Category To");
        var category = await _api.NewCategory("Transfer category");

        var response = await _api.Post("/api/transactions", new { accountId = from, date = "2026-11-08", amountCents = -500, transferAccountId = to, categoryId = category });
        await TestApi.Problem(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Category_on_a_cash_and_loan_transfer_lands_on_the_cash_leg()
    {
        var cash = await _api.CreateAccount("Repay Cash", openingCents: 100000);
        var loan = await _api.CreateAccount("Repay Loan", group: "loan", openingCents: -500000,
            loan: new { rateBasisPoints = 650, repaymentCents = 20000, frequency = "monthly", nextDue = "2026-12-01" });
        var category = await _api.NewCategory("Loan interest");

        // Posted on the loan side; the category belongs on the cash side.
        var row = await _api.CreateTransaction(new { accountId = loan, date = "2026-11-08", amountCents = 20000, transferAccountId = cash, categoryId = category });

        Assert.Equal(JsonValueKind.Null, row.GetProperty("categoryId").ValueKind);
        var cashLeg = (await Legs(row.Id())).Single(l => l.AccountId == cash);
        Assert.Equal(category, cashLeg.CategoryId);
        Assert.Equal(-20000, cashLeg.AmountCents);
    }

    [Fact]
    public async Task Transfer_needs_two_different_accounts()
    {
        var account = await _api.CreateAccount("Self Transfer");
        var response = await _api.Post("/api/transactions", new { accountId = account, date = "2026-11-08", amountCents = -500, transferAccountId = account });
        await TestApi.Problem(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Deleting_a_transfer_whose_other_leg_was_imported_writes_a_tombstone_for_that_leg()
    {
        var imported = await _api.CreateAccount("Imported Leg Account");
        var typed = await _api.CreateAccount("Typed Leg Account");
        var result = await _api.Ingest(imported, new { importId = "leg:1", date = "2026-11-08", amountCents = -700, payeeName = "Own transfer" });
        var importedRow = result.GetProperty("results")[0].GetProperty("transactionId").GetGuid();
        await _api.Ok(_api.Patch($"/api/transactions/{importedRow}", new { transferAccountId = typed }));
        var typedLeg = (await Legs(importedRow)).Single(l => l.AccountId == typed).Id;

        Assert.Equal(HttpStatusCode.NoContent, (await _api.Client.DeleteAsync($"/api/transactions/{typedLeg}")).StatusCode);

        await host.WithDbAsync(async db =>
            Assert.True(await db.Set<ImportTombstone>().AnyAsync(t => t.AccountId == imported && t.ImportId == "leg:1")));
        var again = await _api.Ingest(imported, new { importId = "leg:1", date = "2026-11-08", amountCents = -700, payeeName = "Own transfer" });
        Assert.Equal("previouslyDeleted", again.GetProperty("results")[0].Str("status"));
    }
}
