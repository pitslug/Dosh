using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Budgeting.Api.Tests.Payees;

/// <summary>
/// The one-off start-up step (docs/SPEC.md 4.12, "Provisional payees") that marks provisional the payees the bank feed made
/// before the flag existed: those with at least one row, every one of them (top-level or split line) a bank feed row still
/// waiting for approval. Rows are stored straight into the database, as the feed left them. All names are invented.
/// </summary>
public class ProvisionalPayeesBackfillTests
{
    private static async Task<Guid> PayeeAsync(FixedDateApp app, string name, Guid? budgetId = null)
    {
        var payee = new Payee { Name = name };
        await app.WithDbAsync(async db =>
        {
            db.Add(payee);
            db.Add(new PayeeName { PayeeId = payee.Id, Name = name, NormalisedName = Payee.Normalise(name) });
            await db.SaveChangesAsync();
        }, budgetId);
        return payee.Id;
    }

    /// <summary>A plain row naming the payee: by default a bank feed row waiting for approval, as the feed stores it.</summary>
    private static async Task<Guid> RowAsync(FixedDateApp app, Guid account, Guid payee, string? importId = "bank-feed:", bool waiting = true,
        Guid? budgetId = null, Guid? splitParentId = null)
    {
        var row = new Transaction
        {
            AccountId = account, Date = new DateOnly(2026, 11, 10), AmountCents = -1000, PayeeId = payee,
            ImportId = importId == "bank-feed:" ? importId + Guid.NewGuid().ToString("N") : importId,
            State = waiting ? TransactionState.Uncleared : TransactionState.Cleared, NeedsApproval = waiting,
            SplitParentId = splitParentId, CreatedAt = new DateTimeOffset(2026, 11, 10, 1, 0, 0, TimeSpan.Zero),
        };
        await app.WithDbAsync(async db =>
        {
            db.Add(row);
            await db.SaveChangesAsync();
        }, budgetId);
        return row.Id;
    }

    private static async Task<Dictionary<Guid, bool>> FlagsAsync(FixedDateApp app)
    {
        var flags = new Dictionary<Guid, bool>();
        await app.WithDbAsync(async db => flags = await db.Set<Payee>().IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.IsProvisional));
        return flags;
    }

    private static Task ForgetRunAsync(FixedDateApp app) => app.WithDbAsync(async db =>
    {
        db.RemoveRange(await db.Set<Setting>().Where(s => s.Key.StartsWith(ProvisionalPayeesBackfill.DoneKey)).ToListAsync());
        await db.SaveChangesAsync();
    });

    [Fact]
    public async Task It_marks_exactly_the_payees_whose_every_row_is_a_waiting_bank_feed_row_in_every_budget()
    {
        using var app = new FixedDateApp("2026-11-30");
        var account = await app.Api.CreateAccount("Pb Everyday");
        var fed = await PayeeAsync(app, "Pb Fed Only");
        await RowAsync(app, account, fed);
        await RowAsync(app, account, fed);
        // Each look-alike fails exactly one clause of the rule.
        var mixed = await PayeeAsync(app, "Pb Fed And Typed");
        await RowAsync(app, account, mixed);
        await RowAsync(app, account, mixed, importId: null, waiting: false);
        var approved = await PayeeAsync(app, "Pb Fed Approved");
        await RowAsync(app, account, approved, waiting: false);
        var otherImport = await PayeeAsync(app, "Pb Ingested Waiting");
        await RowAsync(app, account, otherImport, importId: "testbank:1");
        var noRows = await PayeeAsync(app, "Pb No Rows");
        var split = await PayeeAsync(app, "Pb Fed Split");
        var parent = await RowAsync(app, account, split);
        await RowAsync(app, account, split, importId: null, splitParentId: parent);
        var otherBudget = await BudgetKit.CreateBudgetAsync(app.Api.Client, BudgetKit.Name("Pb Other"));
        var otherAccount = await app.Api.ForBudget(otherBudget).CreateAccount("Pb Other Everyday");
        var there = await PayeeAsync(app, "Pb Fed There", otherBudget);
        await RowAsync(app, otherAccount, there, budgetId: otherBudget);
        await ForgetRunAsync(app);

        var marked = await ProvisionalPayeesBackfill.RunAsync(app.Services, NullLogger.Instance);

        Assert.Equal(2, marked);
        var flags = await FlagsAsync(app);
        Assert.True(flags[fed]);
        Assert.True(flags[there]);
        foreach (var id in new[] { mixed, approved, otherImport, noRows, split })
            Assert.False(flags[id], $"Payee {id} was marked provisional.");
    }

    [Fact]
    public async Task It_runs_once_and_a_later_start_changes_nothing()
    {
        using var app = new FixedDateApp("2026-11-30");
        // Start-up already ran it on the empty database and recorded that it did.
        var recorded = false;
        await app.WithDbAsync(async db => recorded = await db.Set<Setting>().AnyAsync(s => s.Key == ProvisionalPayeesBackfill.DoneKey));
        Assert.True(recorded);
        var account = await app.Api.CreateAccount("Pb Once Everyday");
        var fed = await PayeeAsync(app, "Pb Once Fed");
        await RowAsync(app, account, fed);

        Assert.Equal(0, await ProvisionalPayeesBackfill.RunAsync(app.Services, NullLogger.Instance));
        Assert.False((await FlagsAsync(app))[fed]);

        await ForgetRunAsync(app);
        Assert.Equal(1, await ProvisionalPayeesBackfill.RunAsync(app.Services, NullLogger.Instance));
        // A person confirms it; the next start must not mark it again.
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Payee>().SingleAsync(p => p.Id == fed)).IsProvisional = false;
            await db.SaveChangesAsync();
        });

        Assert.Equal(0, await ProvisionalPayeesBackfill.RunAsync(app.Services, NullLogger.Instance));
        Assert.False((await FlagsAsync(app))[fed]);
    }
}
