using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Budgeting.Api.Tests.Ingest;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Budgeting.Api.Tests.Payees;

/// <summary>
/// The one-off start-up step (docs/SPEC.md 4.12, "Provisional payees") that marks provisional the payees the bank feed made
/// before the flag existed: those with at least one row, every one of them (top-level or split line) a bank feed row still
/// waiting for approval. Rows are stored straight into the database, as the feed left them. All names are invented.
/// </summary>
public class ProvisionalPayeesBackfillTests
{
    private static async Task<Guid> PayeeAsync(FixedDateApp app, string name, Guid? budgetId = null, int revision = 0, string? otherName = null)
    {
        var payee = new Payee { Name = name, Revision = revision };
        await app.WithDbAsync(async db =>
        {
            db.Add(payee);
            db.Add(new PayeeName { PayeeId = payee.Id, Name = name, NormalisedName = Payee.Normalise(name) });
            if (otherName is not null) db.Add(new PayeeName { PayeeId = payee.Id, Name = otherName, NormalisedName = Payee.Normalise(otherName) });
            await db.SaveChangesAsync();
        }, budgetId);
        return payee.Id;
    }

    private static async Task<List<string>> KeysAsync(FixedDateApp app)
    {
        var keys = new List<string>();
        await app.WithDbAsync(async db => keys = await db.Set<Setting>().Where(s => s.Key.StartsWith(ProvisionalPayeesBackfill.DoneKey)).Select(s => s.Key).ToListAsync());
        return keys;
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
        // A split line has no import id of its own: it counts as a bank feed row through its parent's.
        var split = await PayeeAsync(app, "Pb Fed Split");
        var parent = await RowAsync(app, account, split);
        await RowAsync(app, account, split, importId: null, splitParentId: parent);
        var typedSplit = await PayeeAsync(app, "Pb Typed Split");
        var typedParent = await RowAsync(app, account, typedSplit, importId: null);
        await RowAsync(app, account, typedSplit, importId: null, splitParentId: typedParent);
        var otherBudget = await BudgetKit.CreateBudgetAsync(app.Api.Client, BudgetKit.Name("Pb Other"));
        var otherAccount = await app.Api.ForBudget(otherBudget).CreateAccount("Pb Other Everyday");
        var there = await PayeeAsync(app, "Pb Fed There", otherBudget);
        await RowAsync(app, otherAccount, there, budgetId: otherBudget);
        await ForgetRunAsync(app);

        var marked = await ProvisionalPayeesBackfill.RunAsync(app.Services, NullLogger.Instance);

        Assert.Equal(3, marked);
        var flags = await FlagsAsync(app);
        Assert.True(flags[fed]);
        Assert.True(flags[there]);
        Assert.True(flags[split]);
        foreach (var id in new[] { mixed, approved, otherImport, noRows, typedSplit })
            Assert.False(flags[id], $"Payee {id} was marked provisional.");
    }

    [Fact]
    public async Task A_split_line_counts_as_a_bank_feed_row_only_through_its_parents_import_id()
    {
        using var app = new FixedDateApp("2026-11-30");
        var account = await app.Api.CreateAccount("Pb Lines Everyday");
        // Only the split-line clause decides: the parent is a waiting bank feed row naming another payee, so this payee's one
        // row is the line, with no import id of its own.
        var lineOnly = await PayeeAsync(app, "Pb Line Only");
        var other = await PayeeAsync(app, "Pb Line Parent");
        var parent = await RowAsync(app, account, other);
        await RowAsync(app, account, lineOnly, importId: null, splitParentId: parent);
        // The same line under a waiting row that did not come from the bank feed.
        var notFed = await PayeeAsync(app, "Pb Line Not Fed");
        var ingested = await PayeeAsync(app, "Pb Line Ingested Parent");
        var ingestedParent = await RowAsync(app, account, ingested, importId: "testbank:9");
        await RowAsync(app, account, notFed, importId: null, splitParentId: ingestedParent);
        await ForgetRunAsync(app);

        await ProvisionalPayeesBackfill.RunAsync(app.Services, NullLogger.Instance);

        var flags = await FlagsAsync(app);
        Assert.True(flags[lineOnly]);
        Assert.False(flags[notFed]);
    }

    [Fact]
    public async Task A_payee_a_person_renamed_or_merged_is_never_marked_each_sign_alone()
    {
        using var app = new FixedDateApp("2026-11-30");
        var account = await app.Api.CreateAccount("Pb Curated Everyday");
        // A rename or merge raises the payee's Revision; a merge or a rename adds a name row. Each look-alike carries one sign only.
        var raised = await PayeeAsync(app, "Pb Curated Raised", revision: 1);
        await RowAsync(app, account, raised);
        var twoNames = await PayeeAsync(app, "Pb Curated Two Names", otherName: "PB CURATED RAW 0001");
        await RowAsync(app, account, twoNames);
        var plain = await PayeeAsync(app, "Pb Curated Plain");
        await RowAsync(app, account, plain);
        await ForgetRunAsync(app);

        Assert.Equal(1, await ProvisionalPayeesBackfill.RunAsync(app.Services, NullLogger.Instance));

        var flags = await FlagsAsync(app);
        Assert.True(flags[plain]);
        Assert.False(flags[raised]);
        Assert.False(flags[twoNames]);
    }

    /// <summary>A budget whose save fails at the database: the race removes its fed payee (and its row) just before the save.</summary>
    private static async Task<(Guid Other, Guid Kept, Guid Failing)> FailingBudgetAsync(FixedDateApp app, RaceBeforeSave race)
    {
        var account = await app.Api.CreateAccount("Pb Fails Everyday");
        var kept = await PayeeAsync(app, "Pb Fails Kept");
        await RowAsync(app, account, kept);
        var other = await BudgetKit.CreateBudgetAsync(app.Api.Client, BudgetKit.Name("Pb Fails Other"));
        var otherAccount = await app.Api.ForBudget(other).CreateAccount("Pb Fails Other Everyday");
        var failing = await PayeeAsync(app, "Pb Fails Lost", other);
        var row = await RowAsync(app, otherAccount, failing, budgetId: other);
        await ForgetRunAsync(app);
        race.When = db => db.ChangeTracker.Entries<Setting>().Any(e => e.State == EntityState.Added && e.Entity.Key.EndsWith(other.ToString(), StringComparison.Ordinal));
        race.Race = () => app.WithDbAsync(async db =>
        {
            db.Remove(await db.Set<Transaction>().SingleAsync(t => t.Id == row));
            db.RemoveRange(await db.Set<PayeeName>().Where(n => n.PayeeId == failing).ToListAsync());
            db.Remove(await db.Set<Payee>().SingleAsync(p => p.Id == failing));
            await db.SaveChangesAsync();
        }, other);
        return (other, kept, failing);
    }

    [Fact]
    public async Task A_budget_that_fails_is_logged_by_id_and_type_while_the_others_are_marked_and_keyed_and_the_run_is_not_recorded()
    {
        var race = new RaceBeforeSave();
        using var app = new FixedDateApp("2026-11-30", race);
        var (other, kept, _) = await FailingBudgetAsync(app, race);
        var logs = new Budgeting.Api.Tests.Auth.LogCapture();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));

        Assert.Equal(1, await ProvisionalPayeesBackfill.RunAsync(app.Services, factory.CreateLogger("test")));

        Assert.True(race.Ran);
        Assert.True((await FlagsAsync(app))[kept]);
        var line = Assert.Single(logs.Lines, l => l.Contains("Provisional payees not marked at start-up for a budget", StringComparison.Ordinal));
        Assert.Contains(other.ToString(), line, StringComparison.Ordinal);
        Assert.Contains(nameof(DbUpdateConcurrencyException), line, StringComparison.Ordinal);
        var keys = await KeysAsync(app);
        Assert.Contains($"{ProvisionalPayeesBackfill.DoneKey}:{TestHost.DefaultBudgetId}", keys);
        Assert.DoesNotContain($"{ProvisionalPayeesBackfill.DoneKey}:{other}", keys);
        Assert.DoesNotContain(ProvisionalPayeesBackfill.DoneKey, keys);
    }

    [Fact]
    public async Task The_next_start_skips_the_budgets_already_keyed_runs_the_failed_one_and_leaves_only_the_instance_key()
    {
        var race = new RaceBeforeSave();
        using var app = new FixedDateApp("2026-11-30", race);
        var (other, kept, _) = await FailingBudgetAsync(app, race);
        await ProvisionalPayeesBackfill.RunAsync(app.Services, NullLogger.Instance);
        // A person confirms the payee in the keyed budget; a fed payee arrives in the failed one.
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Payee>().SingleAsync(p => p.Id == kept)).IsProvisional = false;
            await db.SaveChangesAsync();
        });
        var otherAccount = await app.Api.ForBudget(other).CreateAccount("Pb Fails Later Everyday");
        var later = await PayeeAsync(app, "Pb Fails Later", other);
        await RowAsync(app, otherAccount, later, budgetId: other);

        Assert.Equal(1, await ProvisionalPayeesBackfill.RunAsync(app.Services, NullLogger.Instance));

        var flags = await FlagsAsync(app);
        Assert.False(flags[kept]);
        Assert.True(flags[later]);
        Assert.Equal(new[] { ProvisionalPayeesBackfill.DoneKey }, await KeysAsync(app));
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
