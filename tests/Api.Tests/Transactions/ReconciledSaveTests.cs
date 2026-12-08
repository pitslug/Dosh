using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// Saving a change to a reconciled row (owner, 8 December 2026; docs/SPEC.md 4.4): a category change never asks and the row stays
/// reconciled; a change to a field the reconcile locks (<see cref="ReconciledLock"/>) is refused with code <c>reconciled_locked</c>
/// and words naming the fields, and the same PATCH sent with <c>unlock: true</c> unlocks the row and saves the change in one save
/// and one undo step. All names and figures are invented.
/// </summary>
public class ReconciledSaveTests
{
    private static async Task<(Guid Account, Guid Row, Guid Category)> ReconciledAsync(UndoApp app, string payee = "Invented Corner Shop")
    {
        var account = await app.Api.CreateAccount(Budgets.BudgetKit.Name("Everyday"), openingCents: 100_000, asAt: "2026-11-01");
        var category = await app.Api.Spending();
        var row = (await app.Api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-05", amountCents = -4000, payeeName = payee, memo = "weekly", categoryId = category, cleared = true,
        })).Id();
        var cleared = (await app.Api.Account(account)).Cents("clearedBalanceCents");
        await app.Api.Ok(app.Api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = cleared, addBalancingTransaction = false }));
        return (account, row, category);
    }

    private static async Task<(string? Code, string Detail)> RefusalAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"Expected 409, got {(int)response.StatusCode}: {text}");
        var root = JsonDocument.Parse(text).RootElement;
        return (root.TryGetProperty("code", out var code) ? code.GetString() : null, root.GetProperty("detail").GetString()!);
    }

    private static string Words(string who, string fields) =>
        $"{who} is reconciled. Saving changes its {fields}, so it will be unlocked and go back to cleared, and the account will need reconciling again.";

    [Fact]
    public async Task A_change_to_a_locked_field_is_refused_with_its_code_and_words_naming_the_fields()
    {
        using var app = new UndoApp();
        var (_, row, _) = await ReconciledAsync(app);

        Assert.Equal(("reconciled_locked", Words("Invented Corner Shop", "amount")),
            await RefusalAsync(await app.Api.Patch($"/api/transactions/{row}", new { amountCents = -4100 })));
        Assert.Equal(("reconciled_locked", Words("Invented Corner Shop", "amount and date")),
            await RefusalAsync(await app.Api.Patch($"/api/transactions/{row}", new { amountCents = -4100, date = "2026-11-06" })));
        Assert.Equal(("reconciled_locked", Words("Invented Corner Shop", "amount, date and memo")),
            await RefusalAsync(await app.Api.Patch($"/api/transactions/{row}", new { amountCents = -4100, date = "2026-11-06", memo = "fortnightly" })));
        Assert.Equal(("reconciled_locked", Words("Invented Corner Shop", "payee")),
            await RefusalAsync(await app.Api.Patch($"/api/transactions/{row}", new { payeeName = "Invented Other Shop" })));
        // The preview runs the write's code, so it refuses the same way.
        Assert.Equal(("reconciled_locked", Words("Invented Corner Shop", "amount")),
            await RefusalAsync(await app.Api.Post($"/api/transactions/{row}/allocation-moves", new { amountCents = -4100 })));
        Assert.Equal("reconciled", (await app.RowAsync(row))!.State.ToString().ToLowerInvariant());
    }

    [Fact]
    public async Task A_category_change_alone_saves_without_an_unlock_and_the_row_stays_reconciled()
    {
        using var app = new UndoApp();
        var (_, row, _) = await ReconciledAsync(app);
        var other = await app.Api.NewCategory(Budgets.BudgetKit.Name("Other"));

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { categoryId = other }));

        var stored = (await app.RowAsync(row))!;
        Assert.Equal((other, TransactionState.Reconciled), (stored.CategoryId!.Value, stored.State));
    }

    [Fact]
    public async Task Unlock_with_a_change_unlocks_and_saves_in_one_save_and_one_undo_step()
    {
        using var app = new UndoApp();
        var (account, row, _) = await ReconciledAsync(app);

        var answer = await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { unlock = true, amountCents = -4100, memo = "fortnightly" }));

        var stored = (await app.RowAsync(row))!;
        Assert.Equal((TransactionState.Cleared, -4100L, "fortnightly"), (stored.State, stored.AmountCents, stored.Memo));
        await app.Undo(UndoApp.StepOf(answer));
        var undone = (await app.RowAsync(row))!;
        Assert.Equal((TransactionState.Reconciled, -4000L, "weekly"), (undone.State, undone.AmountCents, undone.Memo));
        Assert.Equal(100_000 - 4000, (await app.Api.Account(account)).Cents("balanceCents"));
    }

    [Fact]
    public async Task Unlock_with_a_change_the_rules_refuse_saves_nothing_and_the_row_stays_reconciled()
    {
        using var app = new UndoApp();
        var (_, row, _) = await ReconciledAsync(app);

        await TestApi.Problem(await app.Api.Patch($"/api/transactions/{row}", new { unlock = true, date = "1800-01-01" }), HttpStatusCode.BadRequest);

        Assert.Equal(TransactionState.Reconciled, (await app.RowAsync(row))!.State);
    }

    [Fact]
    public async Task All_accounts_carries_no_reconciled_counts()
    {
        using var app = new UndoApp();
        await ReconciledAsync(app);

        var read = await app.Api.Get("/api/transactions");

        Assert.False(read.TryGetProperty("reconciledCount", out _), "reconciledCount is still read.");
        Assert.False(read.TryGetProperty("reconciledIncomeCount", out _), "reconciledIncomeCount is still read.");
    }

    [Fact]
    public async Task Delete_on_a_reconciled_row_is_refused_in_the_questions_words_and_unlock_deletes_it_in_one_undo_step()
    {
        using var app = new UndoApp();
        var (account, row, _) = await ReconciledAsync(app);

        Assert.Equal(("reconciled_locked", "Invented Corner Shop is reconciled. Deleting it unlocks it, and the account will need reconciling again."),
            await RefusalAsync(await app.Api.Delete($"/api/transactions/{row}")));
        Assert.Equal(TransactionState.Reconciled, (await app.RowAsync(row))!.State);

        var answer = await app.Api.Ok(app.Api.Delete($"/api/transactions/{row}?unlock=true"));

        Assert.Null(await app.RowAsync(row));
        Assert.Equal(100_000, (await app.Api.Account(account)).Cents("balanceCents"));
        await app.Undo(UndoApp.StepOf(answer));
        Assert.Equal(TransactionState.Reconciled, (await app.RowAsync(row))!.State);
    }

    [Fact]
    public async Task Mark_not_cleared_on_a_reconciled_row_is_refused_in_the_questions_words_and_unlock_does_it_in_one_undo_step()
    {
        using var app = new UndoApp();
        var (_, row, _) = await ReconciledAsync(app);

        Assert.Equal(("reconciled_locked", "Invented Corner Shop is reconciled. Marking it not cleared unlocks it, and the account will need reconciling again."),
            await RefusalAsync(await app.Api.Patch($"/api/transactions/{row}", new { state = "uncleared" })));

        var answer = await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { unlock = true, state = "uncleared" }));

        Assert.Equal(TransactionState.Uncleared, (await app.RowAsync(row))!.State);
        await app.Undo(UndoApp.StepOf(answer));
        Assert.Equal(TransactionState.Reconciled, (await app.RowAsync(row))!.State);
    }
}
