using System.Net;
using System.Text.RegularExpressions;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Undo;

/// <summary>
/// A step whose rows have moved on since is stale and writes nothing; a step whose result would break a rule as things
/// stand now is refused (docs/SPEC.md 4.14). Links, tombstones and races, too.
/// </summary>
public partial class UndoStaleAndRefusedTests
{
    private const string Stale = "This was changed afterwards, so it cannot be undone.";
    private const string Gone = "This cannot be undone: something it used has since been deleted.";

    private static object Purchase(Guid account, Guid category, long cents = -4520, string payee = "Corner Grocer", string date = "2026-11-12") =>
        new { accountId = account, date, amountCents = cents, payeeName = payee, categoryId = category };

    private static async Task AssertStaleAsync(UndoApp app, Guid step)
    {
        var before = await app.StateAsync();
        Assert.Equal(Stale, await UndoApp.Refused(await app.UndoResponse(step), HttpStatusCode.Conflict, "undo_stale"));
        Assert.Equal(before, await app.StateAsync());
    }

    [Fact]
    public async Task Another_edit_between_the_step_and_its_undo_makes_it_stale_and_nothing_is_written()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "mine" })));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { amountCents = -1 }));
        await AssertStaleAsync(app, step);
    }

    [Fact]
    public async Task A_bulk_change_between_the_step_and_its_undo_makes_it_stale()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "mine" })));
        await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids = new[] { row }, action = "clear" }));
        await AssertStaleAsync(app, step);
    }

    [Fact]
    public async Task A_delete_between_the_step_and_its_undo_makes_it_stale()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "mine" })));
        await app.Api.Ok(app.Api.Delete($"/api/transactions/{row}"));
        await AssertStaleAsync(app, step);
    }

    [Fact]
    public async Task A_payee_merge_between_the_step_and_its_undo_makes_it_stale()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var row = (await app.Api.CreateTransaction(Purchase(cash, food, payee: "Fresh Market"))).Id();
        await app.Api.CreateTransaction(Purchase(cash, food, -10, payee: "Big Market"));
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "mine" })));
        var payees = (await app.Api.Get("/api/payees?query=")).EnumerateArray().ToDictionary(p => p.Str("name")!, p => p.Id());
        await app.Api.Ok(app.Api.Post($"/api/payees/{payees["Fresh Market"]}/merge", new { intoId = payees["Big Market"] }));
        await AssertStaleAsync(app, step);
    }

    [Fact]
    public async Task A_link_moved_by_a_bill_edit_between_the_step_and_its_undo_makes_it_stale()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var bill = await MonthlyBillAsync(app, food, 12);
        var add = await app.Api.CreateTransaction(Purchase(cash, food));
        var linkedTo = (await app.RowAsync(add.Id()))!.ScheduledDate;
        Assert.Equal(bill, (await app.RowAsync(add.Id()))!.ScheduledItemId);
        // The re-fit (SPEC 4.15 R5) moves the link to the nearest occurrence of the new day; it is not recorded.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { startDate = "2026-10-01", schedule = new { pattern = "monthlyOnDay", dayOfMonth = 15 } }));
        var moved = (await app.RowAsync(add.Id()))!;
        Assert.Equal(bill, moved.ScheduledItemId);
        Assert.NotEqual(linkedTo, moved.ScheduledDate);
        await AssertStaleAsync(app, UndoApp.StepOf(add));
    }

    private static async Task<Guid> MonthlyBillAsync(UndoApp app, Guid category, int day) =>
        (await app.Api.Ok(app.Api.Post("/api/scheduled-items", new
        {
            kind = "bill", name = "Food bill", amountCents = 4520, categoryId = category, startDate = "2026-10-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = day },
        }))).Id();

    [Fact]
    public async Task Redoing_after_a_later_change_is_stale_with_redo_words()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "mine" })));
        await app.Undo(step);
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { amountCents = -2 }));
        Assert.Equal("This was changed afterwards, so it cannot be redone.",
            await UndoApp.Refused(await app.RedoResponse(step), HttpStatusCode.Conflict, "undo_stale"));
    }

    [Fact]
    public async Task A_field_changed_and_changed_back_by_someone_else_is_not_stale()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "mine" })));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { amountCents = -1 }));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { amountCents = -4520 }));
        await app.Undo(step);
        Assert.Equal("", (await app.RowAsync(row))!.Memo);
    }

    // ---- Refused ----

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-")]
    private static partial Regex AnyGuid();

    private static async Task<string> AssertRefusedAsync(UndoApp app, Guid step)
    {
        var before = await app.StateAsync();
        var detail = await UndoApp.Refused(await app.UndoResponse(step), HttpStatusCode.Conflict, "undo_refused");
        Assert.DoesNotMatch(AnyGuid(), detail);
        Assert.Equal(before, await app.StateAsync());
        return detail;
    }

    [Fact]
    public async Task Undoing_a_delete_onto_an_account_closed_since_is_refused()
    {
        using var app = new UndoApp();
        var (_, food) = await app.HouseholdAsync();
        var spare = await app.Api.CreateAccount("Spare", asAt: "2026-11-01");
        var row = (await app.Api.CreateTransaction(Purchase(spare, food))).Id();
        var delete = UndoApp.StepOf(await app.Api.Ok(app.Api.Delete($"/api/transactions/{row}")));
        await app.Api.Ok(app.Api.Post($"/api/accounts/{spare}/close", null));

        Assert.Equal("This cannot be undone: Spare is closed. Reopen it first.", await AssertRefusedAsync(app, delete));
    }

    [Fact]
    public async Task Undoing_an_add_on_an_account_closed_since_is_refused()
    {
        using var app = new UndoApp();
        var (_, food) = await app.HouseholdAsync();
        var spare = await app.Api.CreateAccount("Spare", asAt: "2026-11-01");
        var add = UndoApp.StepOf(await app.Api.CreateTransaction(Purchase(spare, food)));
        await app.Api.CreateTransaction(new { accountId = spare, date = "2026-11-13", amountCents = 4520, isIncome = true });
        await app.Api.Ok(app.Api.Post($"/api/accounts/{spare}/close", null));

        Assert.Equal("This cannot be undone: Spare is closed. Reopen it first.", await AssertRefusedAsync(app, add));
    }

    [Fact]
    public async Task Undoing_a_delete_whose_payee_was_deleted_since_is_refused()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var row = (await app.Api.CreateTransaction(Purchase(cash, food, payee: "Passing Trade"))).Id();
        var delete = UndoApp.StepOf(await app.Api.Ok(app.Api.Delete($"/api/transactions/{row}")));
        var payee = (await app.Api.Get("/api/payees?query=passing")).EnumerateArray().Single().Id();
        await app.Api.Ok(app.Api.Delete($"/api/payees/{payee}"));

        Assert.Equal(Gone, await AssertRefusedAsync(app, delete));
    }

    [Fact]
    public async Task Undoing_a_delete_whose_category_was_deleted_since_is_refused()
    {
        using var app = new UndoApp();
        var (cash, _) = await app.HouseholdAsync();
        var shortLived = await app.Api.NewCategory("Short Lived");
        var row = (await app.Api.CreateTransaction(Purchase(cash, shortLived))).Id();
        var delete = UndoApp.StepOf(await app.Api.Ok(app.Api.Delete($"/api/transactions/{row}")));
        await app.Api.Ok(app.Api.Delete($"/api/categories/{shortLived}"));

        Assert.Equal(Gone, await AssertRefusedAsync(app, delete));
    }

    // ---- Links ----

    [Fact]
    public async Task Undoing_an_unlink_after_another_row_took_the_occurrence_does_not_link_both()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var bill = await MonthlyBillAsync(app, food, 12);
        var first = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        Assert.Equal(new DateOnly(2026, 11, 12), (await app.RowAsync(first))!.ScheduledDate);
        var unlink = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{first}", new { scheduledItemId = (Guid?)null })));
        var second = (await app.Api.CreateTransaction(Purchase(cash, food, date: "2026-11-13"))).Id();
        Assert.Equal((bill, new DateOnly(2026, 11, 12)), ((await app.RowAsync(second))!.ScheduledItemId, (await app.RowAsync(second))!.ScheduledDate));

        await app.Undo(unlink);

        Assert.Equal(new DateOnly(2026, 11, 12), (await app.RowAsync(second))!.ScheduledDate);
        Assert.NotEqual(new DateOnly(2026, 11, 12), (await app.RowAsync(first))!.ScheduledDate);
    }

    [Fact]
    public async Task A_restored_link_the_schedule_no_longer_allows_is_matched_again()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var bill = await MonthlyBillAsync(app, food, 12);
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        var delete = UndoApp.StepOf(await app.Api.Ok(app.Api.Delete($"/api/transactions/{row}")));
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { startDate = "2026-10-01", schedule = new { pattern = "monthlyOnDay", dayOfMonth = 15 } }));

        await app.Undo(delete);

        var back = (await app.RowAsync(row))!;
        Assert.Equal((bill, new DateOnly(2026, 11, 15)), (back.ScheduledItemId, back.ScheduledDate));
    }

    [Fact]
    public async Task A_restored_link_that_still_fits_comes_back_as_it_was()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var bill = await MonthlyBillAsync(app, food, 12);
        var row = (await app.Api.CreateTransaction(Purchase(cash, food, date: "2026-11-30"))).Id();
        // Linked by hand outside the matching window: automatic matching would never choose it, so only a restore keeps it.
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { scheduledItemId = bill, scheduledDate = "2026-10-12" }));
        var delete = UndoApp.StepOf(await app.Api.Ok(app.Api.Delete($"/api/transactions/{row}")));

        await app.Undo(delete);

        Assert.Equal(new DateOnly(2026, 10, 12), (await app.RowAsync(row))!.ScheduledDate);
    }

    // ---- Tombstones ----

    private static async Task<Guid> IngestAsync(UndoApp app, Guid account, string importId) =>
        (await app.Api.Ingest(account, new { importId, date = "2026-11-15", amountCents = -1_234, payeeName = "Bank Feed Shop" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();

    private static async Task<string> IngestStatusAsync(UndoApp app, Guid account, string importId) =>
        (await app.Api.Ingest(account, new { importId, date = "2026-11-15", amountCents = -1_234, payeeName = "Bank Feed Shop" }))
            .GetProperty("results")[0].Str("status")!;

    [Fact]
    public async Task Undoing_a_delete_of_an_imported_row_removes_its_tombstone_and_redo_puts_it_back()
    {
        using var app = new UndoApp();
        var (cash, _) = await app.HouseholdAsync();
        var row = await IngestAsync(app, cash, "feed:1");
        var delete = UndoApp.StepOf(await app.Api.Ok(app.Api.Delete($"/api/transactions/{row}")));
        Assert.Equal("previouslyDeleted", await IngestStatusAsync(app, cash, "feed:1"));

        await app.Undo(delete);
        Assert.NotNull(await app.RowAsync(row));
        await app.WithDbAsync(async db => Assert.False(await db.Set<ImportTombstone>().AnyAsync()));
        Assert.Equal("duplicate", await IngestStatusAsync(app, cash, "feed:1"));

        await app.Redo(delete);
        Assert.Null(await app.RowAsync(row));
        Assert.Equal("previouslyDeleted", await IngestStatusAsync(app, cash, "feed:1"));
    }

    [Fact]
    public async Task A_tombstone_that_existed_before_the_delete_is_untouched_by_its_undo_and_redo()
    {
        using var app = new UndoApp();
        var (cash, _) = await app.HouseholdAsync();
        var row = await IngestAsync(app, cash, "feed:2");
        var earlier = Guid.NewGuid();
        await app.WithDbAsync(async db =>
        {
            db.Add(new ImportTombstone { Id = earlier, AccountId = cash, ImportId = "feed:2" });
            await db.SaveChangesAsync();
        });
        var delete = UndoApp.StepOf(await app.Api.Ok(app.Api.Delete($"/api/transactions/{row}")));

        await app.Undo(delete);
        await app.WithDbAsync(async db => Assert.Equal([earlier], await db.Set<ImportTombstone>().Select(t => t.Id).ToListAsync()));
        await app.Redo(delete);
        await app.WithDbAsync(async db => Assert.Equal([earlier], await db.Set<ImportTombstone>().Select(t => t.Id).ToListAsync()));
    }

    // ---- Races ----

    private static bool UndoSaving(Microsoft.EntityFrameworkCore.DbContext db) =>
        db.ChangeTracker.Entries<Budgeting.Api.Undo.UndoStep>().Any(e => e.State == EntityState.Modified);

    [Fact]
    public async Task An_edit_interleaved_before_the_undos_save_is_kept_and_the_undo_is_409()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "mine" })));
        app.Race.When = UndoSaving;
        app.Race.Race = async () => await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { amountCents = -77 }));

        var response = await app.UndoResponse(step);

        Assert.True(app.Race.Ran);
        Assert.Contains("try again", await UndoApp.Refused(response, HttpStatusCode.Conflict, code: null));
        var stored = (await app.RowAsync(row))!;
        Assert.Equal(("mine", -77L), (stored.Memo, stored.AmountCents));
    }

    /// <summary>
    /// Lines added under an uncategorised row change none of the parent's fields: only the rows the step does not name
    /// show that its whole transaction is no longer what it expects.
    /// </summary>
    [Fact]
    public async Task Split_lines_added_since_under_a_row_whose_fields_did_not_change_make_the_step_stale()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var fuel = await app.Api.NewCategory("Fuel");
        var row = await IngestAsync(app, cash, "feed:lines");
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "mine" })));
        var parentBefore = (await app.RowAsync(row))!;
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}",
            new { splits = new[] { new { categoryId = food, amountCents = -1_000 }, new { categoryId = fuel, amountCents = -234 } } }));
        var parentAfter = (await app.RowAsync(row))!;
        Assert.Equal((parentBefore.CategoryId, parentBefore.Memo, parentBefore.AmountCents, parentBefore.State),
            (parentAfter.CategoryId, parentAfter.Memo, parentAfter.AmountCents, parentAfter.State));

        await AssertStaleAsync(app, step);
    }

    /// <summary>
    /// The parent of a split keeps every field when lines arrive under an uncategorised row, so only its revision, raised
    /// by every write that adds or replaces lines, tells a holder of the parent that the transaction changed.
    /// </summary>
    [Fact]
    public async Task Split_lines_added_under_a_row_before_the_undos_save_make_the_undo_409()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var fuel = await app.Api.NewCategory("Fuel");
        var row = await IngestAsync(app, cash, "feed:split");
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "mine" })));
        app.Race.When = UndoSaving;
        app.Race.Race = async () => await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}",
            new { splits = new[] { new { categoryId = food, amountCents = -1_000 }, new { categoryId = fuel, amountCents = -234 } } }));

        var response = await app.UndoResponse(step);

        Assert.True(app.Race.Ran);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("mine", (await app.RowAsync(row))!.Memo);
    }

    [Fact]
    public async Task Two_undos_of_one_step_at_once_leave_it_undone_once()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var start = await app.StateAsync();
        var step = UndoApp.StepOf(await app.Api.CreateTransaction(Purchase(cash, food)));
        app.Race.When = UndoSaving;
        app.Race.Race = async () => await app.Undo(step);

        var response = await app.UndoResponse(step);

        Assert.True(app.Race.Ran);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(start, await app.StateAsync());
        await app.Undo(step);
        Assert.Equal(start, await app.StateAsync());
    }

    [Fact]
    public async Task A_reconcile_interleaved_before_an_undo_of_a_reconcile_leaves_one_of_the_two_refused()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -4520, categoryId = food, cleared = true });
        var balance = (await app.Api.Account(cash)).Cents("clearedBalanceCents");
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = balance })));
        app.Race.When = UndoSaving;
        app.Race.Race = async () => await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = balance }));

        var response = await app.UndoResponse(step);

        Assert.True(app.Race.Ran);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await app.WithDbAsync(async db => Assert.Equal(2, await db.Set<Budgeting.Api.Accounts.Reconciliation>().CountAsync()));
        Assert.All(await RowsOfAsync(app, cash), t => Assert.Equal(TransactionState.Reconciled, t.State));
    }

    /// <summary>
    /// Known behaviour, not an accident: an account's reconcile token is a concurrency token, so an account edit that a
    /// reconcile overtook between its read and its save answers the plain 409 and changes nothing.
    /// </summary>
    [Fact]
    public async Task An_account_rename_overtaken_by_a_reconcile_answers_the_plain_409_and_the_reconcile_stands()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -4520, categoryId = food, cleared = true });
        var balance = (await app.Api.Account(cash)).Cents("clearedBalanceCents");
        app.Race.When = db => db.ChangeTracker.Entries<Budgeting.Api.Accounts.Account>()
            .Any(e => e.State == EntityState.Modified && e.Property(a => a.Name).IsModified);
        app.Race.Race = async () => await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = balance }));

        var response = await app.Api.Patch($"/api/accounts/{cash}", new { name = "Renamed" });

        Assert.True(app.Race.Ran);
        Assert.Contains("try again", await UndoApp.Refused(response, HttpStatusCode.Conflict, code: null));
        var account = await app.Api.Account(cash);
        Assert.Equal("Everyday", account.Str("name"));
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, account.GetProperty("lastReconciledAt").ValueKind);
    }

    private static async Task<List<Transaction>> RowsOfAsync(UndoApp app, Guid account)
    {
        var rows = new List<Transaction>();
        await app.WithDbAsync(async db => rows = await db.Set<Transaction>().AsNoTracking().Where(t => t.AccountId == account && t.State != TransactionState.Uncleared).ToListAsync());
        return rows;
    }
}
