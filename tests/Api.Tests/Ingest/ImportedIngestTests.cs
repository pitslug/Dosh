using System.Net;
using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Ingest;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Budgeting.Api.Tests.Ingest.ImportKit;

namespace Budgeting.Api.Tests.Ingest;

/// <summary>
/// The importer's way into <see cref="IngestService"/> (SPEC 4.11, "Ingest"): parameters the HTTP body can never carry,
/// the same shape rules as every write path, and a transfer created whole or not at all.
/// </summary>
public class ImportedIngestTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static async Task<ApiProblem> RefusedAsync(IServiceProvider services, ImportedRow row)
    {
        ApiProblem? problem = null;
        await InScopeAsync(services, async (sp, _) =>
            problem = await Assert.ThrowsAsync<ApiProblem>(() => sp.GetRequiredService<IngestService>().AddImportedAsync(row, DateTimeOffset.UtcNow, true)));
        return problem!;
    }

    [Fact]
    public async Task An_imported_row_keeps_its_category_state_approval_and_memo()
    {
        var account = await _api.CreateAccount("Imported Plain Cash");
        var groceries = await _api.NewCategory("Imported Groceries");

        var result = await AddAsync(host.Services,
            Plain(account, "src:plain-1", categoryId: groceries, state: TransactionState.Cleared, needsApproval: false, memo: "Weekly shop"));

        Assert.Equal(IngestStatus.Created, result.Status);
        var row = await _api.Transaction(account, result.TransactionId!.Value);
        Assert.Equal(groceries, row.GetProperty("categoryId").GetGuid());
        Assert.Equal("cleared", row.Str("state"));
        Assert.False(row.GetProperty("needsApproval").GetBoolean());
        Assert.Equal("Weekly shop", row.Str("memo"));
        Assert.Equal("Corner Store", row.Str("payeeName"));
    }

    [Fact]
    public async Task An_approved_row_can_stay_uncleared()
    {
        var account = await _api.CreateAccount("Imported Approved Cash");
        var result = await AddAsync(host.Services, Plain(account, "src:approved", categoryId: await _api.Spending(), needsApproval: false));
        var row = await _api.Transaction(account, result.TransactionId!.Value);
        Assert.Equal("uncleared", row.Str("state"));
        Assert.False(row.GetProperty("needsApproval").GetBoolean());
    }

    [Fact]
    public async Task An_imported_row_can_be_income_or_a_split_or_a_reconciled_starting_balance()
    {
        var account = await _api.CreateAccount("Imported Shapes Cash");
        var food = await _api.NewCategory("Imported Food");
        var fuel = await _api.NewCategory("Imported Fuel");

        var income = await AddAsync(host.Services, Plain(account, "src:pay", 250000, state: TransactionState.Cleared, needsApproval: false) with { IsIncome = true });
        var split = await AddAsync(host.Services, Plain(account, "src:split", -3000, state: TransactionState.Cleared, needsApproval: false) with
        {
            Splits = [new SplitInput(food, -2000, "Bread"), new SplitInput(fuel, -1000, null)],
        });
        var opening = await AddAsync(host.Services, Plain(account, "src:open", 100000, state: TransactionState.Reconciled, needsApproval: false, payeeName: null)
            with { IsStartingBalance = true });

        Assert.True((await _api.Transaction(account, income.TransactionId!.Value)).GetProperty("isIncome").GetBoolean());
        var splitRow = await _api.Transaction(account, split.TransactionId!.Value);
        Assert.Equal(2, splitRow.GetProperty("splits").GetArrayLength());
        var openingRow = await _api.Transaction(account, opening.TransactionId!.Value);
        Assert.True(openingRow.GetProperty("isStartingBalance").GetBoolean());
        Assert.Equal("reconciled", openingRow.Str("state"));
        Assert.Equal(250000 - 3000 + 100000, (await _api.Account(account)).Cents("balanceCents"));
    }

    [Fact]
    public async Task A_transfer_creates_both_legs_with_their_own_import_id_state_and_memo()
    {
        var from = await _api.CreateAccount("Imported Transfer From");
        var to = await _api.CreateAccount("Imported Transfer To");

        var result = await AddAsync(host.Services,
            Transfer(from, "src:t1-out", to, "src:t1-in", -20000, memo: "To savings", otherMemo: "From everyday", otherState: TransactionState.Cleared, otherNeedsApproval: false));

        Assert.Equal(IngestStatus.Created, result.Status);
        await host.WithDbAsync(async db =>
        {
            var legs = await db.Set<Transaction>().AsNoTracking().Where(t => t.Id == result.TransactionId || t.Id == result.OtherTransactionId).ToListAsync();
            var outLeg = legs.Single(l => l.AccountId == from);
            var inLeg = legs.Single(l => l.AccountId == to);
            Assert.Equal(("src:t1-out", "To savings", TransactionState.Cleared, -20000L), (outLeg.ImportId, outLeg.Memo, outLeg.State, outLeg.AmountCents));
            Assert.Equal(("src:t1-in", "From everyday", TransactionState.Cleared, 20000L), (inLeg.ImportId, inLeg.Memo, inLeg.State, inLeg.AmountCents));
            Assert.False(inLeg.NeedsApproval);
            Assert.Equal(outLeg.TransferPairId, inLeg.TransferPairId);
            Assert.Null(outLeg.PayeeId);
        });
        Assert.Equal(-20000, (await _api.Account(from)).Cents("balanceCents"));
        Assert.Equal(20000, (await _api.Account(to)).Cents("balanceCents"));
    }

    [Fact]
    public async Task A_transfer_may_have_a_leg_on_a_tracking_account_and_its_category_sits_on_the_cash_leg()
    {
        var cash = await _api.CreateAccount("Imported Deposit Cash", openingCents: 1000000);
        var house = await _api.CreateAccount("Imported House", group: "tracking", trackingKind: "property", openingCents: 50000000);
        var deposit = await _api.NewCategory("House deposit");

        var fromHouse = await AddAsync(host.Services, Transfer(house, "src:h-in", cash, "src:h-out", 30000, categoryId: deposit));

        await host.WithDbAsync(async db =>
        {
            var houseLeg = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == fromHouse.TransactionId);
            var cashLeg = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == fromHouse.OtherTransactionId);
            Assert.Null(houseLeg.CategoryId);
            Assert.Equal(deposit, cashLeg.CategoryId);
        });
        var refused = await RefusedAsync(host.Services, Plain(house, "src:h-plain", categoryId: deposit));
        Assert.Equal(409, refused.Status);
    }

    [Fact]
    public async Task The_payees_last_category_is_applied_only_when_not_skipped()
    {
        var account = await _api.CreateAccount("Imported Payee Cash");
        var coffee = await _api.NewCategory("Imported Coffee");
        await _api.CreateTransaction(new { accountId = account, date = "2026-11-02", amountCents = -450, payeeName = "Bean Counter", categoryId = coffee });

        var skipped = await AddAsync(host.Services, Plain(account, "src:coffee-1", -500, payeeName: "Bean Counter"), skipPayeeLastCategory: true);
        var applied = await AddAsync(host.Services, Plain(account, "src:coffee-2", -500, payeeName: "Bean Counter"), skipPayeeLastCategory: false);

        Assert.Equal(System.Text.Json.JsonValueKind.Null, (await _api.Transaction(account, skipped.TransactionId!.Value)).GetProperty("categoryId").ValueKind);
        Assert.Equal(coffee, (await _api.Transaction(account, applied.TransactionId!.Value)).GetProperty("categoryId").GetGuid());
    }

    [Fact]
    public async Task An_imported_row_is_refused_by_the_same_shape_rules_as_every_write_path()
    {
        var cash = await _api.CreateAccount("Imported Refused Cash");
        var card = await _api.CreateAccount("Imported Refused Card", group: "credit");
        var loan = await _api.CreateAccount("Imported Refused Loan", group: "loan",
            loan: new { rateBasisPoints = 600, repaymentCents = 40000, frequency = "monthly", nextDue = "2026-12-01" });

        Assert.Equal("Only a cash account receives income.",
            (await RefusedAsync(host.Services, Plain(card, "src:r1", 5000) with { IsIncome = true })).Message);
        Assert.Equal(409, (await RefusedAsync(host.Services, Plain(cash, "src:r2", state: TransactionState.Cleared))).Status);
        Assert.Equal(400, (await RefusedAsync(host.Services, Transfer(card, "src:r3", loan, "src:r3b"))).Status);
        Assert.Equal(400, (await RefusedAsync(host.Services, Plain(cash, " "))).Status);
        Assert.Equal(400, (await RefusedAsync(host.Services, Plain(cash, "src:r4", date: "1800-01-01"))).Status);
        Assert.Equal(404, (await RefusedAsync(host.Services, Plain(Guid.NewGuid(), "src:r5"))).Status);
        // A transfer whose other leg would be cleared with no category is refused from that side too.
        Assert.Equal(409, (await RefusedAsync(host.Services,
            Transfer(loan, "src:r6", cash, "src:r6b", 40000, state: TransactionState.Uncleared, otherState: TransactionState.Cleared))).Status);

        await _api.Ok(_api.Post($"/api/accounts/{cash}/close", null));
        Assert.Equal(409, (await RefusedAsync(host.Services, Plain(cash, "src:r7", categoryId: await _api.Spending()))).Status);
        await host.WithDbAsync(async db => Assert.Empty((await RowsAsync(db, card)).Concat(await RowsAsync(db, cash))));
    }

    [Fact]
    public async Task An_existing_or_deleted_import_id_creates_nothing()
    {
        var account = await _api.CreateAccount("Imported Twice Cash");
        var first = await AddAsync(host.Services, Plain(account, "src:twice"));
        var again = await AddAsync(host.Services, Plain(account, "src:twice", -9999));
        Assert.Equal((IngestStatus.Duplicate, first.TransactionId), (again.Status, again.TransactionId));

        await _api.Ok(_api.Delete($"/api/transactions/{first.TransactionId}"));
        var afterDelete = await AddAsync(host.Services, Plain(account, "src:twice"));
        Assert.Equal(IngestStatus.PreviouslyDeleted, afterDelete.Status);
        await host.WithDbAsync(async db => Assert.Empty(await RowsAsync(db, account)));
    }

    [Fact]
    public async Task A_transfer_whose_other_side_already_exists_creates_neither_leg()
    {
        var from = await _api.CreateAccount("Imported Half Pair From");
        var to = await _api.CreateAccount("Imported Half Pair To");
        var existing = await AddAsync(host.Services, Plain(to, "src:half-in", 15000));

        var result = await AddAsync(host.Services, Transfer(from, "src:half-out", to, "src:half-in", -15000));

        Assert.Equal(IngestStatus.Duplicate, result.Status);
        Assert.Null(result.TransactionId);
        Assert.Equal(existing.TransactionId, result.OtherTransactionId);
        await host.WithDbAsync(async db =>
        {
            Assert.Empty(await RowsAsync(db, from));
            var only = Assert.Single(await RowsAsync(db, to));
            Assert.Null(only.TransferPairId);
        });
    }

    [Fact]
    public async Task A_transfer_whose_other_side_was_deleted_here_creates_neither_leg()
    {
        var from = await _api.CreateAccount("Imported Deleted Pair From");
        var to = await _api.CreateAccount("Imported Deleted Pair To");
        var deleted = await AddAsync(host.Services, Plain(to, "src:gone-in", 15000));
        await _api.Ok(_api.Delete($"/api/transactions/{deleted.TransactionId}"));

        var result = await AddAsync(host.Services, Transfer(from, "src:gone-out", to, "src:gone-in", -15000));

        Assert.Equal(IngestStatus.PreviouslyDeleted, result.Status);
        await host.WithDbAsync(async db =>
        {
            Assert.Empty(await RowsAsync(db, from));
            Assert.Empty(await RowsAsync(db, to));
        });
    }

    [Fact]
    public async Task The_importers_ingest_saves_nothing_itself()
    {
        var account = await _api.CreateAccount("Imported Unsaved Cash");
        await InScopeAsync(host.Services, async (sp, _) =>
            await sp.GetRequiredService<IngestService>().AddImportedAsync(Plain(account, "src:unsaved"), DateTimeOffset.UtcNow, true));
        await host.WithDbAsync(async db => Assert.Empty(await RowsAsync(db, account)));
    }

    [Fact]
    public async Task Rows_added_earlier_in_the_same_unit_of_work_count_as_existing()
    {
        var from = await _api.CreateAccount("Imported Batch From");
        var to = await _api.CreateAccount("Imported Batch To");
        await InScopeAsync(host.Services, async (sp, db) =>
        {
            var ingest = sp.GetRequiredService<IngestService>();
            Assert.Equal(IngestStatus.Created, (await ingest.AddImportedAsync(Transfer(from, "src:b-out", to, "src:b-in"), DateTimeOffset.UtcNow, true)).Status);
            Assert.Equal(IngestStatus.Duplicate, (await ingest.AddImportedAsync(Plain(to, "src:b-in", 10000), DateTimeOffset.UtcNow, true)).Status);
            await db.SaveChangesAsync();
        });
        await host.WithDbAsync(async db => Assert.Single(await RowsAsync(db, to)));
    }

    /// <summary>System.Text.Json ignores members a record does not have, so the endpoint never sees the importer's fields.</summary>
    [Fact]
    public async Task The_ingest_endpoint_ignores_the_importers_fields_as_it_ignored_any_unknown_field()
    {
        var account = await _api.CreateAccount("Ingest Contract Cash");
        var other = await _api.CreateAccount("Ingest Contract Other");
        var category = await _api.NewCategory("Ingest Contract Category");

        var result = await _api.Ingest(account, new
        {
            importId = "contract:1", date = "2026-11-14", amountCents = 5000, payeeName = "Contract Payee", memo = "m",
            categoryId = category, isIncome = true, state = "reconciled", needsApproval = false, cleared = true,
            splits = new[] { new { categoryId = category, amountCents = 5000 } },
            transfer = new { accountId = other, importId = "contract:2" }, transferAccountId = other, isStartingBalance = true,
            skipPayeeLastCategory = true,
        });

        Assert.Equal(1, result.GetProperty("created").GetInt32());
        Assert.Equal(new[] { "created", "duplicates", "results" }, result.EnumerateObject().Select(p => p.Name).ToArray());
        var row = await _api.Transaction(account, result.GetProperty("results")[0].GetProperty("transactionId").GetGuid());
        Assert.Equal("uncleared", row.Str("state"));
        Assert.True(row.GetProperty("needsApproval").GetBoolean());
        Assert.False(row.GetProperty("isIncome").GetBoolean());
        Assert.False(row.GetProperty("isStartingBalance").GetBoolean());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, row.GetProperty("categoryId").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, row.GetProperty("transferAccountId").ValueKind);
        Assert.Equal(0, row.GetProperty("splits").GetArrayLength());
        Assert.Equal(0, (await _api.Transactions(other)).GetArrayLength());
    }

    [Fact]
    public async Task The_ingest_endpoint_still_refuses_a_tracking_account()
    {
        var house = await _api.CreateAccount("Ingest Contract House", group: "tracking", trackingKind: "other", openingCents: 100);
        var response = await _api.Post($"/api/ingest/accounts/{house}/transactions", new { source = "x", transactions = new[] { new { importId = "h", date = "2026-11-14", amountCents = 1 } } });
        await TestApi.Problem(response, HttpStatusCode.Conflict);
    }
}
