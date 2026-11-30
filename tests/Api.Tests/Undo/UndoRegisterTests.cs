using System.Net;
using System.Text.Json;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Undo;

/// <summary>
/// Each kind of register change is one step that undoes and redoes exactly (docs/SPEC.md 4.14): every field, state, link,
/// balance and budget figure goes back to what it was, and a repeated undo or redo is 200 and changes nothing.
/// </summary>
public class UndoRegisterTests
{
    private static object Purchase(Guid account, Guid category, long cents = -4520, string payee = "Corner Grocer", bool cleared = false) =>
        new { accountId = account, date = "2026-11-12", amountCents = cents, payeeName = payee, categoryId = category, cleared };

    [Fact]
    public async Task Adding_a_plain_row_undoes_and_redoes_exactly()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        await app.RoundTripAsync(() => app.Api.CreateTransaction(Purchase(cash, food)));
    }

    [Fact]
    public async Task Adding_a_transfer_undoes_and_redoes_exactly()
    {
        using var app = new UndoApp();
        var (cash, _) = await app.HouseholdAsync();
        var savings = await app.Api.CreateAccount("Savings", openingCents: 10_000, asAt: "2026-11-01");
        await app.RoundTripAsync(() => app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -20_000, transferAccountId = savings }));
    }

    [Fact]
    public async Task Adding_a_split_undoes_and_redoes_exactly()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var fuel = await app.Api.NewCategory("Fuel");
        await app.RoundTripAsync(() => app.Api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-12", amountCents = -9_000, payeeName = "Servo",
            splits = new[] { new { categoryId = food, amountCents = -2_000, memo = "snacks" }, new { categoryId = fuel, amountCents = -7_000, memo = "" } },
        }));
    }

    [Fact]
    public async Task An_edit_of_fields_undoes_and_redoes_exactly()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var fun = await app.Api.NewCategory("Fun");
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        await app.RoundTripAsync(() => app.Api.Ok(app.Api.Patch($"/api/transactions/{row}",
            new { amountCents = -5_000, memo = "changed", categoryId = fun, date = "2026-11-14", payeeName = "Other Shop" })));
    }

    [Fact]
    public async Task An_edit_that_makes_a_plain_row_a_transfer_undoes_and_redoes_exactly()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var savings = await app.Api.CreateAccount("Savings", asAt: "2026-11-01");
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        await app.RoundTripAsync(() => app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { transferAccountId = savings, categoryId = (Guid?)null, payeeName = (string?)null })));
    }

    [Fact]
    public async Task An_edit_that_makes_a_transfer_a_plain_row_undoes_and_redoes_exactly()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var savings = await app.Api.CreateAccount("Savings", asAt: "2026-11-01");
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -20_000, transferAccountId = savings })).Id();
        await app.RoundTripAsync(() => app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { transferAccountId = (Guid?)null, categoryId = food })));
    }

    [Fact]
    public async Task An_edit_that_replaces_a_splits_lines_undoes_and_redoes_exactly_and_names_the_parent()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var fuel = await app.Api.NewCategory("Fuel");
        var row = (await app.Api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-12", amountCents = -9_000, payeeName = "Servo",
            splits = new[] { new { categoryId = food, amountCents = -2_000 }, new { categoryId = fuel, amountCents = -7_000 } },
        })).Id();

        var step = await app.RoundTripAsync(() => app.Api.Ok(app.Api.Patch($"/api/transactions/{row}",
            new { splits = new[] { new { categoryId = food, amountCents = -4_000 }, new { categoryId = fuel, amountCents = -5_000 } } })));

        var redone = await app.Redo(step);
        Assert.Equal([row], redone.GetProperty("transactionIds").EnumerateArray().Select(e => e.GetGuid()));
        Assert.Empty(redone.GetProperty("months").EnumerateArray());
        Assert.Equal("register", redone.Str("kind"));
        await AssertSplitsHoldTogetherAsync(app);
        await app.Undo(step);
        await AssertSplitsHoldTogetherAsync(app);
    }

    /// <summary>After any undo a split still adds up, and its lines share the parent's date and account.</summary>
    private static async Task AssertSplitsHoldTogetherAsync(UndoApp app) => await app.WithDbAsync(async db =>
    {
        var rows = await db.Set<Transaction>().AsNoTracking().ToListAsync();
        foreach (var parent in rows.Where(r => rows.Any(l => l.SplitParentId == r.Id)))
        {
            var lines = rows.Where(l => l.SplitParentId == parent.Id).ToList();
            Assert.Equal(parent.AmountCents, lines.Sum(l => l.AmountCents));
            Assert.All(lines, l => Assert.Equal((parent.Date, parent.AccountId, parent.State), (l.Date, l.AccountId, l.State)));
        }
    });

    [Fact]
    public async Task Deleting_a_plain_row_a_transfer_and_a_split_each_undo_and_redo_exactly()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var savings = await app.Api.CreateAccount("Savings", asAt: "2026-11-01");
        var fuel = await app.Api.NewCategory("Fuel");
        var plain = (await app.Api.CreateTransaction(Purchase(cash, food, cleared: true))).Id();
        var transfer = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -20_000, transferAccountId = savings })).Id();
        var split = (await app.Api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-13", amountCents = -9_000,
            splits = new[] { new { categoryId = food, amountCents = -2_000 }, new { categoryId = fuel, amountCents = -7_000 } },
        })).Id();

        foreach (var id in new[] { plain, transfer, split })
        {
            await app.RoundTripAsync(() => app.Api.Ok(app.Api.Delete($"/api/transactions/{id}")));
            var restored = await app.Redo((await LastStepAsync(app)));
            await app.Undo(restored.Id());
            await AssertSplitsHoldTogetherAsync(app);
        }
    }

    private static async Task<Guid> LastStepAsync(UndoApp app)
    {
        var id = Guid.Empty;
        await app.WithDbAsync(async db => id = (await db.Set<Budgeting.Api.Undo.UndoStep>().AsNoTracking().ToListAsync()).OrderBy(s => s.CreatedTicks).Last().Id);
        return id;
    }

    [Fact]
    public async Task Deleting_answers_200_with_the_step()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        var response = await app.Api.Delete($"/api/transactions/{row}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        UndoApp.StepOf(JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement);
    }

    [Fact]
    public async Task A_tick_an_untick_an_approve_and_an_unlock_each_undo_and_redo_exactly()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        await app.RoundTripAsync(() => app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { cleared = true })));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { cleared = true }));
        await app.RoundTripAsync(() => app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { cleared = false })));

        // Approving is clearing: undone, the row is Uncleared and waiting for approval again, together.
        var ingested = (await app.Api.Ingest(cash, new { importId = "bank:1", date = "2026-11-15", amountCents = -4_520, payeeName = "Corner Grocer" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();
        var approve = await app.RoundTripAsync(() => app.Api.Ok(app.Api.Patch($"/api/transactions/{ingested}", new { categoryId = food, cleared = true })));
        var waiting = (await app.RowAsync(ingested))!;
        Assert.Equal((TransactionState.Uncleared, true), (waiting.State, waiting.NeedsApproval));
        await app.Redo(approve);

        var balance = (await app.Api.Account(cash)).Cents("clearedBalanceCents");
        await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = balance }));
        var unlock = await app.RoundTripAsync(() => app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { unlock = true })));
        // Undoing an unlock locks the row again.
        Assert.Equal(TransactionState.Reconciled, (await app.RowAsync(row))!.State);
        await app.Redo(unlock);
        Assert.Equal(TransactionState.Cleared, (await app.RowAsync(row))!.State);
    }

    [Fact]
    public async Task An_unlock_of_a_row_that_is_not_locked_records_no_step()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        var answer = await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { unlock = true }));
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("undoStepId").ValueKind);
    }

    [Fact]
    public async Task Bulk_clear_set_category_and_delete_each_undo_and_redo_exactly_and_hold_only_the_rows_they_changed()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var fun = await app.Api.NewCategory("Fun");
        var ids = new List<Guid>();
        foreach (var cents in new[] { -100, -200, -300 })
            ids.Add((await app.Api.CreateTransaction(Purchase(cash, food, cents))).Id());
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{ids[2]}", new { cleared = true }));

        var clear = await app.RoundTripAsync(() => app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids, action = "clear" })));
        var redone = await app.Redo(clear);
        Assert.Equal(ids.Take(2).Order(), redone.GetProperty("transactionIds").EnumerateArray().Select(e => e.GetGuid()).Order());
        await app.Undo(clear);
        await app.RoundTripAsync(() => app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids, action = "setCategory", categoryId = fun })));
        await app.RoundTripAsync(() => app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids, action = "delete" })));
    }

    [Fact]
    public async Task A_bulk_action_that_changes_nothing_records_no_step()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        var answer = await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids = new[] { row }, action = "unclear" }));
        Assert.Equal(0, answer.GetProperty("changed").GetInt32());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("undoStepId").ValueKind);
    }

    [Fact]
    public async Task A_reconcile_with_a_balancing_row_undoes_to_exactly_its_rows_cleared_and_no_record_and_redoes()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var cleared = (await app.Api.CreateTransaction(Purchase(cash, food, cleared: true))).Id();
        var uncleared = (await app.Api.CreateTransaction(Purchase(cash, food, -700))).Id();
        var balance = (await app.Api.Account(cash)).Cents("clearedBalanceCents");

        var step = await app.RoundTripAsync(() => app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = balance + 1_000, addBalancingTransaction = true })));

        Assert.Equal(TransactionState.Cleared, (await app.RowAsync(cleared))!.State);
        Assert.Equal(TransactionState.Uncleared, (await app.RowAsync(uncleared))!.State);
        Assert.Equal(JsonValueKind.Null, (await app.Api.Account(cash)).GetProperty("lastReconciledAt").ValueKind);
        await app.WithDbAsync(async db => Assert.False(await db.Set<Transaction>().AnyAsync(t => t.IsBalancing)));
        await app.Redo(step);
        Assert.Equal(TransactionState.Reconciled, (await app.RowAsync(cleared))!.State);
        Assert.NotEqual(JsonValueKind.Null, (await app.Api.Account(cash)).GetProperty("lastReconciledAt").ValueKind);
    }

    [Fact]
    public async Task A_reconcile_that_reconciles_nothing_records_no_step()
    {
        using var app = new UndoApp();
        var (cash, _) = await app.HouseholdAsync();
        var answer = await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = 1, addBalancingTransaction = false }));
        Assert.False(answer.GetProperty("reconciled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("undoStepId").ValueKind);
    }

    [Fact]
    public async Task A_second_reconcile_in_between_makes_undoing_the_first_stale_and_writes_nothing()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        await app.Api.CreateTransaction(Purchase(cash, food, cleared: true));
        var balance = (await app.Api.Account(cash)).Cents("clearedBalanceCents");
        var first = UndoApp.StepOf(await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = balance })));
        await app.Api.CreateTransaction(Purchase(cash, food, -100, cleared: true));
        await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = balance - 100 }));
        var before = await app.StateAsync();

        var detail = await UndoApp.Refused(await app.UndoResponse(first), HttpStatusCode.Conflict, "undo_stale");

        Assert.Equal("Everyday has been reconciled again since, so this cannot be undone.", detail);
        Assert.Equal(before, await app.StateAsync());
    }

    [Fact]
    public async Task Undoing_a_tick_on_one_leg_of_a_transfer_works_after_the_other_leg_was_ticked_or_reconciled_and_leaves_it_alone()
    {
        using var app = new UndoApp();
        var (cash, _) = await app.HouseholdAsync();
        var savings = await app.Api.CreateAccount("Savings", openingCents: 10_000, asAt: "2026-11-01");
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -20_000, transferAccountId = savings })).Id();
        var leg = (await app.Api.Transactions(savings)).EnumerateArray().Single(t => !t.GetProperty("isStartingBalance").GetBoolean()).Id();

        var tick = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { cleared = true })));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{leg}", new { cleared = true }));
        var legBefore = (await app.RowAsync(leg))!;

        await app.Undo(tick);
        Assert.Equal(TransactionState.Uncleared, (await app.RowAsync(row))!.State);
        Assert.Equal((legBefore.State, legBefore.Revision), ((await app.RowAsync(leg))!.State, (await app.RowAsync(leg))!.Revision));

        await app.Redo(tick);
        var balance = (await app.Api.Account(savings)).Cents("clearedBalanceCents");
        await app.Api.Ok(app.Api.Post($"/api/accounts/{savings}/reconcile", new { bankBalanceCents = balance }));
        var lockedLeg = (await app.RowAsync(leg))!;
        await app.Undo(tick);
        Assert.Equal(TransactionState.Uncleared, (await app.RowAsync(row))!.State);
        Assert.Equal((TransactionState.Reconciled, lockedLeg.Revision), ((await app.RowAsync(leg))!.State, (await app.RowAsync(leg))!.Revision));
    }

    [Fact]
    public async Task A_split_added_by_another_edit_to_a_row_an_earlier_step_edited_makes_that_step_stale()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var fuel = await app.Api.NewCategory("Fuel");
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        var memo = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "first edit" })));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new
        {
            categoryId = (Guid?)null,
            splits = new[] { new { categoryId = food, amountCents = -2_000 }, new { categoryId = fuel, amountCents = -2_520 } },
        }));
        var before = await app.StateAsync();

        await UndoApp.Refused(await app.UndoResponse(memo), HttpStatusCode.Conflict, "undo_stale");
        Assert.Equal(before, await app.StateAsync());
    }

    [Fact]
    public async Task A_persons_own_chain_add_edit_undo_edit_undo_add_works()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var start = await app.StateAsync();
        var created = await app.Api.CreateTransaction(Purchase(cash, food));
        var add = UndoApp.StepOf(created);
        var added = await app.StateAsync();
        var edit = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{created.Id()}", new { memo = "edited", amountCents = -100 })));

        await app.Undo(edit);
        Assert.Equal(added, await app.StateAsync());
        await app.Undo(add);
        Assert.Equal(start, await app.StateAsync());
        await app.Redo(add);
        await app.Redo(edit);
        Assert.Equal("edited", (await app.RowAsync(created.Id()))!.Memo);
    }

    [Fact]
    public async Task A_row_re_added_by_undo_starts_above_the_revision_it_had_when_removed()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var row = (await app.Api.CreateTransaction(Purchase(cash, food))).Id();
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "one" }));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { memo = "two" }));
        var revision = (await app.RowAsync(row))!.Revision;
        var delete = UndoApp.StepOf(await app.Api.Ok(app.Api.Delete($"/api/transactions/{row}")));

        await app.Undo(delete);
        var back = (await app.RowAsync(row))!.Revision;
        Assert.True(back > revision, $"{back} should be above {revision}");
        await app.Redo(delete);
        await app.Undo(delete);
        Assert.True((await app.RowAsync(row))!.Revision > back);
    }

    [Fact]
    public async Task Each_write_answer_carries_its_step_and_lists_carry_none()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var created = await app.Api.CreateTransaction(Purchase(cash, food, cleared: true));
        UndoApp.StepOf(created);
        UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{created.Id()}", new { memo = "x" })));
        UndoApp.StepOf(await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids = new[] { created.Id() }, action = "unclear" })));
        Assert.All((await app.Api.Transactions(cash)).EnumerateArray(), t => Assert.Equal(JsonValueKind.Null, t.GetProperty("undoStepId").ValueKind));
        var balance = (await app.Api.Account(cash)).Cents("clearedBalanceCents");
        UndoApp.StepOf(await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = balance })));
    }
}
