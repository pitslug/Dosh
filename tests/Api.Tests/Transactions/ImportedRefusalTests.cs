using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Ingest;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Budgeting.Api.Tests.Ingest.ImportKit;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// The importer's writes refuse before they change anything (a refusal leaves the unit of work as it was), never make
/// a starting balance part of a transfer, and see what earlier calls in the same unit of work did.
/// </summary>
public class ImportedRefusalTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static bool HasChanges(AppDbContext db) =>
        db.ChangeTracker.Entries().Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted);

    /// <summary>Loads the row (if any), applies, expects a refusal, and checks the unit of work holds no change.</summary>
    private async Task<ApiProblem> RefusedAsync(Guid? rowId, ImportedRow fields, ImportedRow? formerOtherSide = null)
    {
        ApiProblem? problem = null;
        await InScopeAsync(host.Services, async (sp, db) =>
        {
            var row = rowId is Guid id ? await db.Set<Transaction>().SingleAsync(t => t.Id == id) : null;
            problem = await Assert.ThrowsAsync<ApiProblem>(() => sp.GetRequiredService<TransactionWriter>().ApplyImportedAsync(row, fields, formerOtherSide));
            Assert.False(HasChanges(db), "A refused import changed the unit of work.");
        });
        return problem!;
    }

    [Fact]
    public async Task A_starting_balance_is_never_made_a_transfer_leg()
    {
        var a = await _api.CreateAccount("Leg Refused A");
        var b = await _api.CreateAccount("Leg Refused B");
        await AddAsync(host.Services, Plain(b, "src:sb-b", 50000, state: TransactionState.Cleared, needsApproval: false, payeeName: null) with { IsStartingBalance = true });

        var refused = await RefusedAsync(null, Transfer(a, "src:sb-a", b, "src:sb-b", -50000));

        Assert.Equal(409, refused.Status);
        await host.WithDbAsync(async db =>
        {
            Assert.Empty(await RowsAsync(db, a));
            var opening = Assert.Single(await RowsAsync(db, b));
            Assert.True(opening.IsStartingBalance);
            Assert.Null(opening.TransferPairId);
        });
    }

    [Fact]
    public async Task A_balancing_row_is_never_made_a_transfer_leg()
    {
        var a = await _api.CreateAccount("Balancing Leg A");
        var b = await _api.CreateAccount("Balancing Leg B");
        await host.WithDbAsync(async db =>
        {
            db.Add(new Transaction { AccountId = b, Date = new DateOnly(2026, 11, 10), AmountCents = 100, IsIncome = true, IsBalancing = true,
                State = TransactionState.Cleared, ImportId = "src:bal-b", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });
        Assert.Equal(409, (await RefusedAsync(null, Transfer(a, "src:bal-a", b, "src:bal-b", -100))).Status);
    }

    [Fact]
    public async Task Each_refusal_about_the_other_leg_leaves_the_unit_of_work_unchanged()
    {
        var a = await _api.CreateAccount("Refusal Order A");
        var b = await _api.CreateAccount("Refusal Order B");
        var c = await _api.CreateAccount("Refusal Order C");
        var spending = await _api.Spending();

        // Already part of another transfer.
        await AddAsync(host.Services, Transfer(b, "src:ro-b1", c, "src:ro-c1"));
        var plainA = await AddAsync(host.Services, Plain(a, "src:ro-a1", -10000, categoryId: spending));
        Assert.Contains("another transfer", (await RefusedAsync(plainA.TransactionId, Transfer(a, "src:ro-a1", b, "src:ro-b1"))).Message);

        // Deleted here.
        var gone = await AddAsync(host.Services, Plain(b, "src:ro-b2", 10000));
        await _api.Ok(_api.Delete($"/api/transactions/{gone.TransactionId}"));
        Assert.Contains("deleted here", (await RefusedAsync(plainA.TransactionId, Transfer(a, "src:ro-a1", b, "src:ro-b2"))).Message);

        // The other side's memo is too long.
        Assert.Equal(400, (await RefusedAsync(plainA.TransactionId, Transfer(a, "src:ro-a1", b, "src:ro-b3", otherMemo: new string('m', 1001)))).Status);

        // A kept leg that is reconciled would change.
        var pair = await AddAsync(host.Services, Transfer(a, "src:ro-a4", c, "src:ro-c4", -2500, otherState: TransactionState.Cleared, otherNeedsApproval: false));
        var cleared = (await RowsAsync2(c)).Where(t => t.State == TransactionState.Cleared).Sum(t => t.AmountCents);
        await _api.Ok(_api.Post($"/api/accounts/{c}/reconcile", new { bankBalanceCents = cleared }));
        Assert.Equal(TransactionRules.OtherLegReconciled,
            (await RefusedAsync(pair.TransactionId, Transfer(a, "src:ro-a4", c, "src:ro-c4", -2600, otherState: TransactionState.Reconciled, otherNeedsApproval: false))).Message);

        // A reconciled former leg cannot be released.
        Assert.Equal(TransactionRules.OtherLegReconciled,
            (await RefusedAsync(pair.TransactionId, Plain(a, "src:ro-a4", -2500, categoryId: spending))).Message);

        // A former leg whose new plain shape is refused.
        var free = await AddAsync(host.Services, Transfer(a, "src:ro-a5", b, "src:ro-b5"));
        Assert.Equal(409, (await RefusedAsync(free.TransactionId, Plain(a, "src:ro-a5", -10000, categoryId: spending),
            formerOtherSide: Plain(b, "src:ro-b5", 10000, state: TransactionState.Cleared))).Status);

        // A reconciled other side found by import id.
        var lockedFound = await AddAsync(host.Services, Plain(c, "src:ro-c6", 700, categoryId: spending, state: TransactionState.Cleared, needsApproval: false));
        var c6 = (await RowsAsync2(c)).Where(t => t.State != TransactionState.Uncleared).Sum(t => t.AmountCents);
        await _api.Ok(_api.Post($"/api/accounts/{c}/reconcile", new { bankBalanceCents = c6 }));
        Assert.Equal(TransactionRules.OtherLegReconciled, (await RefusedAsync(plainA.TransactionId, Transfer(a, "src:ro-a1", c, "src:ro-c6", -700))).Message);
        Assert.NotNull(lockedFound.TransactionId);
    }

    private async Task<List<Transaction>> RowsAsync2(Guid account)
    {
        var rows = new List<Transaction>();
        await host.WithDbAsync(async db => rows = (await RowsAsync(db, account)).Where(t => t.SplitParentId == null).ToList());
        return rows;
    }

    [Fact]
    public async Task Removing_a_transfer_created_earlier_in_the_same_unit_of_work_removes_both_legs()
    {
        var a = await _api.CreateAccount("Same Unit Remove A");
        var b = await _api.CreateAccount("Same Unit Remove B");
        await InScopeAsync(host.Services, async (sp, db) =>
        {
            var result = await sp.GetRequiredService<IngestService>().AddImportedAsync(Transfer(a, "src:su-a", b, "src:su-b"), DateTimeOffset.UtcNow, true);
            var row = db.Set<Transaction>().Local.Single(t => t.Id == result.TransactionId);
            await sp.GetRequiredService<TransactionWriter>().RemoveImportedAsync(row);
            await db.SaveChangesAsync();
        });
        await host.WithDbAsync(async db =>
        {
            Assert.Empty(await RowsAsync(db, a));
            Assert.Empty(await RowsAsync(db, b));
        });
    }

    [Fact]
    public async Task Applying_to_a_split_added_earlier_in_the_same_unit_of_work_replaces_its_lines()
    {
        var a = await _api.CreateAccount("Same Unit Split");
        var food = await _api.NewCategory("Same Unit Food");
        var fuel = await _api.NewCategory("Same Unit Fuel");
        var fields = Plain(a, "src:su-split", -3000) with { Splits = [new SplitInput(food, -2000, null), new SplitInput(fuel, -1000, null)] };
        await InScopeAsync(host.Services, async (sp, db) =>
        {
            var result = await sp.GetRequiredService<IngestService>().AddImportedAsync(fields, DateTimeOffset.UtcNow, true);
            var row = db.Set<Transaction>().Local.Single(t => t.Id == result.TransactionId);
            await sp.GetRequiredService<TransactionWriter>().ApplyImportedAsync(row, fields with { Splits = [new SplitInput(food, -3000, "All food")] });
            await db.SaveChangesAsync();
        });
        await host.WithDbAsync(async db =>
        {
            var rows = await RowsAsync(db, a);
            var line = Assert.Single(rows, r => r.SplitParentId is not null);
            Assert.Equal((-3000L, "All food"), (line.AmountCents, line.Memo));
        });
    }

    [Fact]
    public async Task A_split_added_earlier_in_the_same_unit_of_work_loses_its_lines_when_it_becomes_a_leg()
    {
        var a = await _api.CreateAccount("Same Unit Leg A");
        var b = await _api.CreateAccount("Same Unit Leg B");
        var food = await _api.NewCategory("Same Unit Leg Food");
        await InScopeAsync(host.Services, async (sp, db) =>
        {
            await sp.GetRequiredService<IngestService>().AddImportedAsync(
                Plain(b, "src:sul-b", 4000) with { Splits = [new SplitInput(food, 4000, null)] }, DateTimeOffset.UtcNow, true);
            await sp.GetRequiredService<TransactionWriter>().ApplyImportedAsync(null, Transfer(a, "src:sul-a", b, "src:sul-b", -4000));
            await db.SaveChangesAsync();
        });
        await host.WithDbAsync(async db =>
        {
            var leg = Assert.Single(await RowsAsync(db, b));
            Assert.NotNull(leg.TransferPairId);
            Assert.Equal(4000, (await RowsAsync(db, a)).Sum(t => -t.AmountCents));
        });
    }
}
