using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Budgets;
using Microsoft.Extensions.DependencyInjection;
using Budgeting.Api.Transactions;
using Budgeting.Api.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Undo;

/// <summary>Who may reach a step, and how long steps are kept (docs/SPEC.md 4.14, "Scope" and "Keeping").</summary>
public class UndoStepAccessTests
{
    private const string GoneDetail = "This can no longer be undone.";

    private static object Purchase(Guid account, Guid category, long cents = -100) =>
        new { accountId = account, date = "2026-11-12", amountCents = cents, categoryId = category };

    private static async Task<string> BodyAsync(HttpResponseMessage response)
    {
        var node = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        node.Remove("traceId");
        return $"{(int)response.StatusCode} {node.ToJsonString()}";
    }

    /// <summary>docs/SPEC.md 4.15: the images lost the link fields, so steps written before that (format 1) are gone.</summary>
    [Fact]
    public async Task A_step_of_format_1_from_before_the_links_were_dropped_answers_undo_step_gone()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var step = UndoApp.StepOf(await app.Api.CreateTransaction(Purchase(cash, food, -650)));
        var fresh = await BodyAsync(await app.UndoResponse(Guid.NewGuid()));
        await app.WithDbAsync(async db =>
        {
            (await db.Set<UndoStep>().SingleAsync(s => s.Id == step)).Format = 1;
            await db.SaveChangesAsync();
        });

        Assert.Equal(2, UndoStep.CurrentFormat);
        var answer = await app.UndoResponse(step);
        Assert.Equal(HttpStatusCode.NotFound, answer.StatusCode);
        Assert.Equal(fresh, await BodyAsync(answer));
        Assert.Contains(UndoService.GoneCode, fresh);
    }

    [Fact]
    public async Task Another_persons_step_an_unknown_id_a_pruned_step_a_step_of_another_format_and_a_malformed_id_answer_the_same_404()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var member = await BudgetKit.AddUserAsync(app.Services, "undo.member");
        await BudgetKit.GrantAsync(app.Services, member, TestHost.DefaultBudgetId);
        var memberApi = new TestApi(app.ClientAs(member));

        var pruned = UndoApp.StepOf(await app.Api.CreateTransaction(Purchase(cash, food)));
        var theirs = UndoApp.StepOf(await memberApi.CreateTransaction(Purchase(cash, food, -200)));
        var mine = Guid.Empty;
        for (var i = 0; i < UndoJournal.KeptPerPerson; i++) mine = UndoApp.StepOf(await app.Api.CreateTransaction(Purchase(cash, food, -400 - i)));
        var otherFormat = UndoApp.StepOf(await app.Api.CreateTransaction(Purchase(cash, food, -300)));
        await app.WithDbAsync(async db =>
        {
            Assert.False(await db.Set<UndoStep>().AnyAsync(s => s.Id == pruned));
            (await db.Set<UndoStep>().SingleAsync(s => s.Id == otherFormat)).Format = UndoStep.CurrentFormat + 1;
            await db.SaveChangesAsync();
        });

        var answers = new List<string>
        {
            await BodyAsync(await app.UndoResponse(pruned)),
            await BodyAsync(await app.UndoResponse(theirs)),
            await BodyAsync(await app.RedoResponse(theirs)),
            await BodyAsync(await app.UndoResponse(mine, memberApi)),
            await BodyAsync(await app.UndoResponse(Guid.NewGuid())),
            await BodyAsync(await app.UndoResponse(otherFormat)),
            await BodyAsync(await app.Api.Post("/api/undo-steps/not-a-step/undo", null)),
            await BodyAsync(await app.Api.Post("/api/undo-steps/not-a-step/redo", null)),
        };

        Assert.Single(answers.Distinct());
        Assert.Equal(GoneDetail, await UndoApp.Refused(await app.UndoResponse(Guid.NewGuid()), HttpStatusCode.NotFound, "undo_step_gone"));
        // The member can undo their own.
        await app.Api.Ok(app.UndoResponse(theirs, memberApi));
    }

    /// <summary>
    /// Through the endpoints every race on a step is also caught by row revisions, the serialisable transaction or the
    /// content check, so the step's own token is proven here, at the store: of two writers that read the step, the second
    /// to flip it is refused.
    /// </summary>
    [Fact]
    public async Task Of_two_writers_that_read_a_step_the_second_to_flip_it_is_refused()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var step = UndoApp.StepOf(await app.Api.CreateTransaction(Purchase(cash, food)));

        await using var first = app.Services.CreateAsyncScope();
        await using var second = app.Services.CreateAsyncScope();
        AppDbContext Db(AsyncServiceScope scope)
        {
            scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(TestHost.DefaultBudgetId);
            return scope.ServiceProvider.GetRequiredService<AppDbContext>();
        }
        var a = Db(first);
        var b = Db(second);
        var stepA = await a.Set<UndoStep>().SingleAsync(s => s.Id == step);
        var stepB = await b.Set<UndoStep>().SingleAsync(s => s.Id == step);

        // A flip raises the step's Version, its concurrency token, as UndoService does.
        stepA.IsUndone = true;
        stepA.Version++;
        await a.SaveChangesAsync();
        stepB.IsUndone = true;
        stepB.Version++;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => b.SaveChangesAsync());
    }

    [Fact]
    public async Task Each_person_keeps_their_newest_twenty_and_pruning_happens_after_the_write()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var steps = new List<Guid>();
        for (var i = 0; i < UndoJournal.KeptPerPerson + 2; i++)
            steps.Add(UndoApp.StepOf(await app.Api.CreateTransaction(Purchase(cash, food, -100 - i))));

        Assert.Equal(UndoJournal.KeptPerPerson, await app.StepCountAsync());
        foreach (var gone in steps.Take(2))
            await UndoApp.Refused(await app.UndoResponse(gone), HttpStatusCode.NotFound, "undo_step_gone");
        await app.Undo(steps[2]);
    }

    [Fact]
    public async Task Steps_older_than_a_day_are_removed_after_any_write_and_answer_gone_even_before_they_are()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var old = UndoApp.StepOf(await app.Api.CreateTransaction(Purchase(cash, food)));
        app.Clock.Advance(TimeSpan.FromHours(24) + TimeSpan.FromSeconds(1));

        // Never pruned yet, but older than a day: gone all the same.
        await UndoApp.Refused(await app.UndoResponse(old), HttpStatusCode.NotFound, "undo_step_gone");
        await app.WithDbAsync(async db => Assert.True(await db.Set<UndoStep>().AnyAsync(s => s.Id == old)));

        var member = await BudgetKit.AddUserAsync(app.Services, "undo.pruner");
        await BudgetKit.GrantAsync(app.Services, member, TestHost.DefaultBudgetId);
        await new TestApi(app.ClientAs(member)).CreateTransaction(Purchase(cash, food, -5));

        // Anyone's write prunes every step in the budget older than a day.
        await app.WithDbAsync(async db => Assert.False(await db.Set<UndoStep>().AnyAsync(s => s.Id == old)));
    }

    [Fact]
    public async Task Two_overlapping_writes_at_the_limit_both_succeed()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        for (var i = 0; i < UndoJournal.KeptPerPerson; i++) await app.Api.CreateTransaction(Purchase(cash, food, -100 - i));
        Guid? inner = null;
        app.Race.When = db => db.ChangeTracker.Entries<UndoStep>().Any(e => e.State == EntityState.Added);
        app.Race.Race = async () => inner = UndoApp.StepOf(await app.Api.CreateTransaction(Purchase(cash, food, -999)));

        var outer = UndoApp.StepOf(await app.Api.CreateTransaction(Purchase(cash, food, -998)));

        Assert.True(app.Race.Ran);
        Assert.Equal(UndoJournal.KeptPerPerson, await app.StepCountAsync());
        await app.Undo(outer);
        await app.Undo(inner!.Value);
    }

    [Fact]
    public async Task A_pruning_failure_does_not_fail_the_write_an_allocation_write_included()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-02", amountCents = 100_000, isIncome = true });
        for (var i = 0; i < UndoJournal.KeptPerPerson; i++) await app.Api.CreateTransaction(Purchase(cash, food, -100 - i));
        app.Prune.On = true;

        var row = await app.Api.CreateTransaction(Purchase(cash, food, -5));
        var allocation = await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{food}", new { allocatedCents = 1_000 }));
        var funded = await app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded", new { }));

        Assert.True(app.Prune.Refused >= 2, $"pruning was tried {app.Prune.Refused} times");
        await app.Undo(UndoApp.StepOf(row));
        await app.Undo(UndoApp.StepOf(allocation));
        Assert.Equal(JsonValueKind.Null, funded.GetProperty("undoStepId").ValueKind); // nothing needed funding
    }

    [Fact]
    public async Task A_bulk_clear_of_more_rows_than_the_largest_step_is_refused_and_changes_nothing()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var plain = new List<Guid>();
        var ids = new List<Guid>();
        // Bulk ids are capped at the largest step (docs/SPEC.md 4.4), so a change larger than it touches more rows than it names:
        // split rows, each with one line, which a clear changes too.
        var splits = UndoJournal.MaxRows / 2 + 1;
        await app.WithDbAsync(async db =>
        {
            for (var i = 0; i < UndoJournal.MaxRows; i++)
            {
                var row = new Transaction { AccountId = cash, Date = new DateOnly(2026, 11, 9), AmountCents = -1, CategoryId = food, CreatedAt = DateTimeOffset.UnixEpoch.AddSeconds(i) };
                db.Add(row);
                plain.Add(row.Id);
            }
            for (var i = 0; i < splits; i++)
            {
                var row = new Transaction { AccountId = cash, Date = new DateOnly(2026, 11, 10), AmountCents = -1, CreatedAt = DateTimeOffset.UnixEpoch.AddDays(1).AddSeconds(2 * i) };
                db.Add(row);
                db.Add(new Transaction
                {
                    AccountId = cash, Date = row.Date, AmountCents = -1, CategoryId = food, SplitParentId = row.Id, CreatedAt = DateTimeOffset.UnixEpoch.AddDays(1).AddSeconds(2 * i + 1),
                });
                ids.Add(row.Id);
            }
            await db.SaveChangesAsync();
        });

        // As many rows as the largest step is still one step.
        var at = await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids = plain, action = "setCategory", categoryId = await app.Api.NewCategory("Other") }));
        UndoApp.StepOf(at);

        var steps = await app.StepCountAsync();
        var over = await app.Api.Post("/api/transactions/bulk", new { ids, action = "clear" });

        await AssertTooLargeAsync(over, "That is too many to change at once. Change fewer at a time.");
        Assert.Equal(TransactionState.Uncleared, (await app.RowAsync(ids[0]))!.State);
        Assert.Equal(TransactionState.Uncleared, (await app.RowAsync(ids[^1]))!.State);
        Assert.Equal(steps, await app.StepCountAsync());
    }

    [Fact]
    public async Task A_bulk_delete_of_more_transfer_legs_than_the_largest_step_holds_is_refused_and_deletes_nothing()
    {
        using var app = new UndoApp();
        var (cash, _) = await app.HouseholdAsync();
        var savings = await app.Api.CreateAccount("Savings", openingCents: 0, asAt: "2026-11-01");
        var ids = new List<Guid>();
        // Each transfer named brings its other leg: one more than half the largest step is more rows than it holds.
        var transfers = UndoJournal.MaxRows / 2 + 1;
        await app.WithDbAsync(async db =>
        {
            for (var i = 0; i < transfers; i++)
            {
                var pair = Guid.NewGuid();
                var at = DateTimeOffset.UnixEpoch.AddSeconds(2 * i);
                var leg = new Transaction { AccountId = cash, Date = new DateOnly(2026, 11, 9), AmountCents = -1, TransferAccountId = savings, TransferPairId = pair, CreatedAt = at };
                db.Add(leg);
                db.Add(new Transaction { AccountId = savings, Date = leg.Date, AmountCents = 1, TransferAccountId = cash, TransferPairId = pair, CreatedAt = at.AddSeconds(1) });
                ids.Add(leg.Id);
            }
            await db.SaveChangesAsync();
        });

        var over = await app.Api.Post("/api/transactions/bulk", new { ids, action = "delete" });

        await AssertTooLargeAsync(over, "That is too many to delete at once. Delete fewer at a time.");
        Assert.NotNull(await app.RowAsync(ids[0]));
        Assert.NotNull(await app.RowAsync(ids[^1]));
    }

    [Fact]
    public async Task A_bulk_delete_of_imported_rows_whose_tombstones_make_more_than_the_largest_step_is_refused()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var ids = new List<Guid>();
        // Each imported row deleted leaves a tombstone, which the step holds too.
        var rows = UndoJournal.MaxRows / 2 + 1;
        await app.WithDbAsync(async db =>
        {
            for (var i = 0; i < rows; i++)
            {
                var row = new Transaction
                {
                    AccountId = cash, Date = new DateOnly(2026, 11, 9), AmountCents = -1, CategoryId = food, ImportId = $"big-delete:{i}",
                    CreatedAt = DateTimeOffset.UnixEpoch.AddSeconds(i),
                };
                db.Add(row);
                ids.Add(row.Id);
            }
            await db.SaveChangesAsync();
        });

        var over = await app.Api.Post("/api/transactions/bulk", new { ids, action = "delete" });

        await AssertTooLargeAsync(over, "That is too many to delete at once. Delete fewer at a time.");
        Assert.NotNull(await app.RowAsync(ids[0]));
        var tombstones = 0;
        await app.WithDbAsync(async db => tombstones = await db.Set<ImportTombstone>().CountAsync(t => t.AccountId == cash));
        Assert.Equal(0, tombstones);
    }

    [Fact]
    public async Task A_bulk_category_change_moving_allocations_over_lone_legs_too_many_for_one_step_is_refused()
    {
        using var app = new UndoApp();
        var (cash, _) = await app.HouseholdAsync();
        var savings = await app.Api.CreateAccount("Lone Savings", openingCents: 0, asAt: "2026-11-01");
        var other = await app.Api.NewCategory("Lone Other");
        var ids = new List<Guid>();
        // setCategory changes only the rows it names; a lone leg sharing its pair id with another row (data written outside the
        // app) brings that row into the step, so one more than half the largest step is more rows than it holds.
        var legs = UndoJournal.MaxRows / 2 + 1;
        await app.WithDbAsync(async db =>
        {
            for (var i = 0; i < legs; i++)
            {
                var pair = Guid.NewGuid();
                var at = DateTimeOffset.UnixEpoch.AddSeconds(2 * i);
                var leg = new Transaction { AccountId = cash, Date = new DateOnly(2026, 11, 9), AmountCents = -1, TransferAccountId = savings, TransferPairId = pair, CreatedAt = at };
                db.Add(leg);
                // Shares the pair id but does not mirror the leg, so both are lone.
                db.Add(new Transaction { AccountId = savings, Date = leg.Date, AmountCents = 2, TransferAccountId = cash, TransferPairId = pair, CreatedAt = at.AddSeconds(1) });
                ids.Add(leg.Id);
            }
            await db.SaveChangesAsync();
        });

        var over = await app.Api.Post("/api/transactions/bulk", new { ids, action = "setCategory", categoryId = other, moveAllocations = true });

        await AssertTooLargeAsync(over, "That is too many to change at once. Change fewer at a time.");
        Assert.Null((await app.RowAsync(ids[0]))!.CategoryId);
        Assert.Null((await app.RowAsync(ids[^1]))!.CategoryId);
    }

    [Fact]
    public async Task A_reconcile_of_more_rows_than_the_largest_step_records_no_step_but_is_made()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var ids = new List<Guid>();
        var rows = UndoJournal.MaxRows + 1;
        await app.WithDbAsync(async db =>
        {
            for (var i = 0; i < rows; i++)
            {
                var row = new Transaction
                {
                    AccountId = cash, Date = new DateOnly(2026, 11, 9), AmountCents = -1, CategoryId = food, State = TransactionState.Cleared,
                    CreatedAt = DateTimeOffset.UnixEpoch.AddSeconds(i),
                };
                db.Add(row);
                ids.Add(row.Id);
            }
            await db.SaveChangesAsync();
        });

        // Only a bulk action is refused for its size (docs/SPEC.md 4.14): any other write still saves, with no step.
        var done = await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = 500_000 - rows, addBalancingTransaction = false }));

        Assert.Equal(JsonValueKind.Null, done.GetProperty("undoStepId").ValueKind);
        Assert.Equal(TransactionState.Reconciled, (await app.RowAsync(ids[0]))!.State);
        Assert.Equal(TransactionState.Reconciled, (await app.RowAsync(ids[^1]))!.State);
    }

    private static async Task AssertTooLargeAsync(HttpResponseMessage response, string detail)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        Assert.Equal("bulk_too_large", (string?)body["code"]);
        Assert.Equal(detail, (string?)body["detail"]);
    }
}
