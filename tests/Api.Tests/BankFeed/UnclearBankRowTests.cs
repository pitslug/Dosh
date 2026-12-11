using System.Text.Json;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// A person marking a bank feed row not cleared puts it back to To approve (docs/SPEC.md 4.20): Uncleared and waiting for
/// approval, with its split lines, by every hand write. All values are synthetic.
/// </summary>
public class UnclearBankRowTests
{
    private const string Bank = "acct-unclear";

    /// <summary>An account with one bank row, given a category and approved: Cleared.</summary>
    private static async Task<(Guid Account, Guid Row)> ApprovedAsync(BankFeedApp app, TestApi api)
    {
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        await PullKit.PullAsync(app, connection);
        var row = Assert.Single(await PullKit.RowsAsync(app, account)).Id;
        await api.Ok(api.Patch($"/api/transactions/{row}", new { categoryId = await api.Spending(), approveIfReady = true }));
        await StateIs(app, row, TransactionState.Cleared, false);
        return (account, row);
    }

    private static async Task StateIs(BankFeedApp app, Guid id, TransactionState state, bool waiting)
    {
        var row = (await MatchKit.RowAsync(app, id))!;
        Assert.Equal((state, waiting), (row.State, row.NeedsApproval));
    }

    private static Task<JsonElement> Unclear(TestApi api, Guid id, string path) => path switch
    {
        "state" => api.Ok(api.Patch($"/api/transactions/{id}", new { state = "uncleared" })),
        "cleared" => api.Ok(api.Patch($"/api/transactions/{id}", new { cleared = false })),
        "bulk" => api.Ok(api.Post("/api/transactions/bulk", new { ids = new[] { id }, action = "unclear" })),
        "unlock" => api.Ok(api.Patch($"/api/transactions/{id}", new { unlock = true, state = "uncleared" })),
        _ => throw new ArgumentException(path),
    };

    [Theory]
    [InlineData("state")]
    [InlineData("cleared")]
    [InlineData("bulk")]
    [InlineData("unlock")]
    public async Task Marking_a_bank_row_not_cleared_makes_it_wait_for_approval_and_undo_and_redo_restore_it(string path)
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, row) = await ApprovedAsync(app, api);
        var before = TransactionState.Cleared;
        if (path == "unlock")
        {
            var bank = (await api.Account(account)).Cents("clearedBalanceCents");
            await api.Ok(api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = bank, addBalancingTransaction = false }));
            before = TransactionState.Reconciled;
        }
        await StateIs(app, row, before, false);

        var step = (await Unclear(api, row, path)).GetProperty("undoStepId").GetGuid();
        await StateIs(app, row, TransactionState.Uncleared, true);

        await api.Ok(api.Post($"/api/undo-steps/{step}/undo", null));
        await StateIs(app, row, before, false);
        await api.Ok(api.Post($"/api/undo-steps/{step}/redo", null));
        await StateIs(app, row, TransactionState.Uncleared, true);
    }

    [Theory]
    [InlineData("state")]
    [InlineData("bulk")]
    public async Task A_split_bank_rows_lines_wait_with_it(string path)
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, row) = await ApprovedAsync(app, api);
        await api.Ok(api.Patch($"/api/transactions/{row}", new
        {
            categoryId = (Guid?)null,
            splits = new object[] { new { categoryId = await api.Spending(), amountCents = -4000 }, new { categoryId = await api.Spending(), amountCents = -250 } },
        }));
        await StateIs(app, row, TransactionState.Cleared, false);

        await Unclear(api, row, path);

        var rows = await MatchKit.AllOnAsync(app, account);
        var own = rows.Where(t => t.Id == row || t.SplitParentId == row).ToList();
        Assert.Equal(3, own.Count);
        foreach (var t in own) Assert.Equal((TransactionState.Uncleared, true), (t.State, t.NeedsApproval));
    }

    [Fact]
    public async Task A_bank_row_marked_not_cleared_and_split_in_one_write_waits_with_its_new_lines()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, row) = await ApprovedAsync(app, api);

        await api.Ok(api.Patch($"/api/transactions/{row}", new
        {
            state = "uncleared",
            categoryId = (Guid?)null,
            splits = new object[] { new { categoryId = await api.Spending(), amountCents = -4000 }, new { categoryId = await api.Spending(), amountCents = -250 } },
        }));

        var own = (await MatchKit.AllOnAsync(app, account)).Where(t => t.Id == row || t.SplitParentId == row).ToList();
        Assert.Equal(3, own.Count);
        foreach (var t in own) Assert.Equal((TransactionState.Uncleared, true), (t.State, t.NeedsApproval));
    }

    [Theory]
    [InlineData("state")]
    [InlineData("bulk")]
    public async Task A_transfers_bank_leg_waits_and_its_other_leg_stays_as_it_was(string path)
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, other) = (await PullKit.AccountAsync(app), await PullKit.AccountAsync(app));
        var leg = (await api.CreateTransaction(new { accountId = account, date = "2026-11-12", amountCents = -4250, transferAccountId = other, cleared = true })).Id();
        var otherLeg = Assert.Single(await MatchKit.AllOnAsync(app, other), t => t.TransferPairId is not null).Id;
        await api.Ok(api.Patch($"/api/transactions/{otherLeg}", new { state = "cleared" }));
        // Both legs came from a bank feed: only the one named changes.
        await MatchKit.SetAsync(app, leg, t => t.ImportId = "bank-feed:leg");
        await MatchKit.SetAsync(app, otherLeg, t => t.ImportId = "bank-feed:other-leg");

        await Unclear(api, leg, path);

        await StateIs(app, leg, TransactionState.Uncleared, true);
        await StateIs(app, otherLeg, TransactionState.Cleared, false);
    }

    [Theory]
    [InlineData(null, "state")]
    [InlineData(null, "bulk")]
    [InlineData("ynab:row-1", "state")]
    [InlineData("ynab:row-1", "bulk")]
    [InlineData("shop:row-1", "state")]
    [InlineData("shop:row-1", "bulk")]
    public async Task A_row_the_bank_feed_did_not_bring_becomes_not_cleared_as_before(string? importId, string path)
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var row = await MatchKit.TypedAsync(api, await PullKit.AccountAsync(app), "2026-11-12", -4250);
        await MatchKit.SetAsync(app, row, t => t.ImportId = importId);

        await Unclear(api, row, path);

        await StateIs(app, row, TransactionState.Uncleared, false);
    }

    [Fact]
    public async Task A_matched_row_marked_not_cleared_is_a_proposed_match_again_and_may_be_unmatched()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-10", -4250);
        await PullKit.PullAsync(app, connection);
        await api.Ok(api.Patch($"/api/transactions/{typed}", new { state = "cleared" }));
        Assert.False((await api.Transaction(account, typed)).GetProperty("proposedMatch").GetBoolean());

        await Unclear(api, typed, "state");

        Assert.True((await api.Transaction(account, typed)).GetProperty("proposedMatch").GetBoolean());
        await api.Ok(api.Post($"/api/transactions/{typed}/unmatch", null));
        Assert.Null((await MatchKit.RowAsync(app, typed))!.ImportId);
        Assert.Single(await PullKit.RowsAsync(app, account));
    }

    [Fact]
    public async Task A_bank_row_already_not_cleared_keeps_its_state_whatever_else_is_edited()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (_, row) = await ApprovedAsync(app, api);
        // As stored before this rule: approved, and marked not cleared since.
        await MatchKit.SetAsync(app, row, t => t.State = TransactionState.Uncleared);

        await api.Ok(api.Patch($"/api/transactions/{row}", new { memo = "a note" }));
        await StateIs(app, row, TransactionState.Uncleared, false);
        await api.Ok(api.Patch($"/api/transactions/{row}", new { state = "uncleared" }));
        await StateIs(app, row, TransactionState.Uncleared, false);

        // Its next tick puts it on the path: cleared, then back to waiting.
        await api.Ok(api.Patch($"/api/transactions/{row}", new { state = "cleared" }));
        await Unclear(api, row, "state");
        await StateIs(app, row, TransactionState.Uncleared, true);
    }

    [Fact]
    public async Task Unlock_and_save_leaves_a_reconciled_bank_row_cleared()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (_, row) = await ApprovedAsync(app, api);
        await MatchKit.SetAsync(app, row, t => t.State = TransactionState.Reconciled);

        await api.Ok(api.Patch($"/api/transactions/{row}", new { unlock = true, memo = "a note" }));

        await StateIs(app, row, TransactionState.Cleared, false);
    }
}
