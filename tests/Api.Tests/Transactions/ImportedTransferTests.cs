using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Budgeting.Api.Tests.Ingest.ImportKit;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// Imported transfers in <see cref="TransactionWriter"/> (SPEC 4.11): each leg keeps its own import id, state and memo;
/// a plain row becomes a transfer by linking to the other side's own row; a transfer becomes a plain row by releasing its
/// other leg; and nothing the importer removes leaves a tombstone, while a person's delete still does.
/// </summary>
public class ImportedTransferTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    /// <summary>Applies <paramref name="fields"/> to the stored row (or creates it) and saves.</summary>
    private Task ApplyAsync(Guid? rowId, ImportedRow fields, ImportedRow? formerOtherSide = null) =>
        InScopeAsync(host.Services, async (sp, db) =>
        {
            var row = rowId is Guid id ? await db.Set<Transaction>().SingleAsync(t => t.Id == id) : null;
            await sp.GetRequiredService<TransactionWriter>().ApplyImportedAsync(row, fields, formerOtherSide);
            await db.SaveChangesAsync();
        });

    private async Task<Transaction> RowAsync(Guid accountId, string importId)
    {
        Transaction? row = null;
        await host.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.AccountId == accountId && t.ImportId == importId));
        return row!;
    }

    private async Task<int> CountAsync(Guid accountId)
    {
        var count = 0;
        await host.WithDbAsync(async db => count = (await RowsAsync(db, accountId)).Count(t => t.SplitParentId == null));
        return count;
    }

    private async Task AssertNoTombstonesAsync(params Guid[] accounts)
    {
        await host.WithDbAsync(async db =>
        {
            foreach (var account in accounts) Assert.Empty(await TombstonesAsync(db, account));
        });
    }

    [Fact]
    public async Task A_plain_row_becomes_a_transfer_with_the_other_sides_row_already_here()
    {
        var a = await _api.CreateAccount("Becomes Transfer A");
        var b = await _api.CreateAccount("Becomes Transfer B");
        var spending = await _api.Spending();
        var outRow = await AddAsync(host.Services, Plain(a, "src:p2t-out", -7000, categoryId: spending));
        await AddAsync(host.Services, Plain(b, "src:p2t-in", 7000, categoryId: spending));

        await ApplyAsync(outRow.TransactionId, Transfer(a, "src:p2t-out", b, "src:p2t-in", -7000, otherMemo: "In", otherState: TransactionState.Cleared));

        var outLeg = await RowAsync(a, "src:p2t-out");
        var inLeg = await RowAsync(b, "src:p2t-in");
        Assert.Equal(outRow.TransactionId, outLeg.Id);
        Assert.NotNull(outLeg.TransferPairId);
        Assert.Equal(outLeg.TransferPairId, inLeg.TransferPairId);
        Assert.Equal((b, a), (outLeg.TransferAccountId!.Value, inLeg.TransferAccountId!.Value));
        Assert.Null(inLeg.CategoryId);
        Assert.Null(inLeg.PayeeId);
        Assert.Equal(("In", TransactionState.Cleared), (inLeg.Memo, inLeg.State));
        Assert.Equal((1, 1), (await CountAsync(a), await CountAsync(b)));
        Assert.Equal(-7000, (await _api.Account(a)).Cents("balanceCents"));
        Assert.Equal(7000, (await _api.Account(b)).Cents("balanceCents"));
        await AssertNoTombstonesAsync(a, b);
    }

    [Fact]
    public async Task A_plain_row_becomes_a_transfer_and_the_other_side_is_created_with_its_own_import_id()
    {
        var a = await _api.CreateAccount("Gains Leg A");
        var b = await _api.CreateAccount("Gains Leg B");
        var outRow = await AddAsync(host.Services, Plain(a, "src:gain-out", -4000, categoryId: await _api.Spending()));

        await ApplyAsync(outRow.TransactionId, Transfer(a, "src:gain-out", b, "src:gain-in", -4000));

        var inLeg = await RowAsync(b, "src:gain-in");
        Assert.Equal((await RowAsync(a, "src:gain-out")).TransferPairId, inLeg.TransferPairId);
        Assert.Equal((1, 1), (await CountAsync(a), await CountAsync(b)));
        Assert.Equal(4000, (await _api.Account(b)).Cents("balanceCents"));

        // Applying the same pair again changes nothing and creates nothing.
        await ApplyAsync(outRow.TransactionId, Transfer(a, "src:gain-out", b, "src:gain-in", -4000));
        Assert.Equal((1, 1), (await CountAsync(a), await CountAsync(b)));
        Assert.Equal(inLeg.Revision, (await RowAsync(b, "src:gain-in")).Revision);
    }

    [Fact]
    public async Task A_transfer_becomes_a_plain_row_and_the_other_side_the_source_no_longer_has_goes_without_a_tombstone()
    {
        var a = await _api.CreateAccount("Loses Leg A");
        var b = await _api.CreateAccount("Loses Leg B");
        var pair = await AddAsync(host.Services, Transfer(a, "src:lose-out", b, "src:lose-in", -6000));

        await ApplyAsync(pair.TransactionId, Plain(a, "src:lose-out", -6000, categoryId: await _api.Spending(), state: TransactionState.Cleared, needsApproval: false));

        var plain = await RowAsync(a, "src:lose-out");
        Assert.Null(plain.TransferPairId);
        Assert.Null(plain.TransferAccountId);
        Assert.Equal(0, await CountAsync(b));
        Assert.Equal(0, (await _api.Account(b)).Cents("balanceCents"));
        Assert.Equal(-6000, (await _api.Account(a)).Cents("balanceCents"));
        await AssertNoTombstonesAsync(a, b);
    }

    [Fact]
    public async Task A_transfer_becomes_a_plain_row_and_the_other_side_the_source_still_has_becomes_its_own_plain_row()
    {
        var a = await _api.CreateAccount("Splits Pair A");
        var b = await _api.CreateAccount("Splits Pair B");
        var spending = await _api.Spending();
        var pair = await AddAsync(host.Services, Transfer(a, "src:apart-out", b, "src:apart-in", -5000));

        await ApplyAsync(pair.TransactionId, Plain(a, "src:apart-out", -5000, categoryId: spending),
            formerOtherSide: Plain(b, "src:apart-in", 5000, payeeName: "Refund Shop", memo: "Now a refund") with { IsIncome = true });

        var outRow = await RowAsync(a, "src:apart-out");
        var inRow = await RowAsync(b, "src:apart-in");
        Assert.Null(outRow.TransferPairId);
        Assert.Null(inRow.TransferPairId);
        Assert.Null(inRow.TransferAccountId);
        Assert.True(inRow.IsIncome);
        Assert.Equal("Now a refund", inRow.Memo);
        Assert.Equal(5000, (await _api.Account(b)).Cents("balanceCents"));
        await AssertNoTombstonesAsync(a, b);
    }

    [Fact]
    public async Task Removing_a_row_the_source_no_longer_has_writes_no_tombstone_but_a_persons_delete_does()
    {
        var a = await _api.CreateAccount("Removed Rows A");
        var b = await _api.CreateAccount("Removed Rows B");
        var plain = await AddAsync(host.Services, Plain(a, "src:rm-plain"));
        var pair = await AddAsync(host.Services, Transfer(a, "src:rm-out", b, "src:rm-in"));
        var byHand = await AddAsync(host.Services, Transfer(a, "src:hand-out", b, "src:hand-in"));

        foreach (var id in new[] { plain.TransactionId!.Value, pair.TransactionId!.Value })
            await InScopeAsync(host.Services, async (sp, db) =>
            {
                await sp.GetRequiredService<TransactionWriter>().RemoveImportedAsync(await db.Set<Transaction>().SingleAsync(t => t.Id == id));
                await db.SaveChangesAsync();
            });
        await AssertNoTombstonesAsync(a, b);
        Assert.Equal((1, 1), (await CountAsync(a), await CountAsync(b)));

        await _api.Ok(_api.Delete($"/api/transactions/{byHand.TransactionId}"));
        await host.WithDbAsync(async db =>
        {
            Assert.Equal("src:hand-out", Assert.Single(await TombstonesAsync(db, a)).ImportId);
            Assert.Equal("src:hand-in", Assert.Single(await TombstonesAsync(db, b)).ImportId);
        });
    }

    [Fact]
    public async Task A_reconciled_other_side_is_never_changed_by_an_import()
    {
        var a = await _api.CreateAccount("Locked Side A");
        var b = await _api.CreateAccount("Locked Side B");
        var spending = await _api.Spending();
        var outRow = await AddAsync(host.Services, Plain(a, "src:lock-out", -3000, categoryId: spending));
        await AddAsync(host.Services, Plain(b, "src:lock-in", 3000, categoryId: spending, state: TransactionState.Cleared, needsApproval: false));
        await _api.Ok(_api.Post($"/api/accounts/{b}/reconcile", new { bankBalanceCents = 3000 }));

        await InScopeAsync(host.Services, async (sp, db) =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == outRow.TransactionId);
            var refused = await Assert.ThrowsAsync<ApiProblem>(() =>
                sp.GetRequiredService<TransactionWriter>().ApplyImportedAsync(row, Transfer(a, "src:lock-out", b, "src:lock-in", -3000)));
            Assert.Equal(TransactionRules.OtherLegReconciled, refused.Message);
        });
    }

    [Fact]
    public async Task A_plain_row_never_becomes_a_transfer_to_a_side_deleted_here()
    {
        var a = await _api.CreateAccount("Tombstoned Side A");
        var b = await _api.CreateAccount("Tombstoned Side B");
        var outRow = await AddAsync(host.Services, Plain(a, "src:ts-out", -3000, categoryId: await _api.Spending()));
        var inRow = await AddAsync(host.Services, Plain(b, "src:ts-in", 3000));
        await _api.Ok(_api.Delete($"/api/transactions/{inRow.TransactionId}"));

        await InScopeAsync(host.Services, async (sp, db) =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == outRow.TransactionId);
            await Assert.ThrowsAsync<ApiProblem>(() =>
                sp.GetRequiredService<TransactionWriter>().ApplyImportedAsync(row, Transfer(a, "src:ts-out", b, "src:ts-in", -3000)));
        });
        Assert.Equal(0, await CountAsync(b));
    }

    [Fact]
    public async Task An_imported_update_keeps_an_unchanged_split_and_replaces_a_changed_one()
    {
        var a = await _api.CreateAccount("Imported Split Update");
        var food = await _api.NewCategory("Split Update Food");
        var fuel = await _api.NewCategory("Split Update Fuel");
        var fields = Plain(a, "src:split-upd", -3000) with { Splits = [new SplitInput(food, -2000, null), new SplitInput(fuel, -1000, null)] };
        var created = await AddAsync(host.Services, fields);
        List<Guid> LineIds(List<Transaction> rows) => rows.Where(r => r.SplitParentId == created.TransactionId).Select(r => r.Id).Order().ToList();
        var before = new List<Guid>();
        await host.WithDbAsync(async db => before = LineIds(await RowsAsync(db, a)));

        await ApplyAsync(created.TransactionId, fields with { Memo = "Same lines" });
        var kept = new List<Guid>();
        await host.WithDbAsync(async db => kept = LineIds(await RowsAsync(db, a)));
        Assert.Equal(before, kept);

        await ApplyAsync(created.TransactionId, fields with { Splits = [new SplitInput(food, -3000, null)] });
        await host.WithDbAsync(async db =>
        {
            var lines = (await RowsAsync(db, a)).Where(r => r.SplitParentId == created.TransactionId).ToList();
            Assert.Equal(-3000, Assert.Single(lines).AmountCents);
        });
    }
}
