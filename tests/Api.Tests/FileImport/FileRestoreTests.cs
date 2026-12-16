using Budgeting.Api.BankFeed;
using Budgeting.Api.Ingest;
using Budgeting.Api.Tests.BankFeed;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.FileImport;

/// <summary>
/// Bringing deleted rows back (docs/SPEC.md 4.31): a row whose import id is held only in a tombstone stays deleted unless the
/// import asks for it, and then enters through the fed path exactly as a new row does, its tombstone removed in the same save.
/// Driven at <see cref="IngestService"/>, as the import drives it. All values are synthetic.
/// </summary>
public class FileRestoreTests
{
    private static FeedRow Row(Guid account, string date, long cents) => FileKit.Row(account, date, cents);

    private static Task<List<IngestStatus>> FedAsync(BankFeedApp app, Guid account, IReadOnlyCollection<string>? bringBack, params FeedRow[] rows) =>
        FileKit.FedAsync(app, account, bringBack, rows);

    private static Task<List<string>> TombstonesAsync(BankFeedApp app, Guid account) => FileKit.TombstonesAsync(app, account);

    private static Task<Transaction?> StoredAsync(BankFeedApp app, Guid account, string importId) => FileKit.StoredAsync(app, account, importId);

    [Fact]
    public async Task A_deleted_file_row_stays_deleted_unless_brought_back_and_then_its_tombstone_goes_in_the_same_save()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var row = Row(account, "2026-11-12", -4250);
        Assert.Equal([IngestStatus.Created], await FedAsync(app, account, null, row));
        var stored = (await StoredAsync(app, account, row.ImportId))!;
        await api.Ok(api.Delete($"/api/transactions/{stored.Id}"));
        Assert.Equal([row.ImportId], await TombstonesAsync(app, account));

        // Without the choice: kept deleted.
        Assert.Equal([IngestStatus.PreviouslyDeleted], await FedAsync(app, account, null, row));
        Assert.Null(await StoredAsync(app, account, row.ImportId));
        Assert.Equal([row.ImportId], await TombstonesAsync(app, account));

        // With it: back, waiting for approval, its tombstone gone.
        Assert.Equal([IngestStatus.Created], await FedAsync(app, account, [row.ImportId], row));
        var back = (await StoredAsync(app, account, row.ImportId))!;
        Assert.Equal((-4250L, TransactionState.Uncleared, true), (back.AmountCents, back.State, back.NeedsApproval));
        Assert.Empty(await TombstonesAsync(app, account));
    }

    [Fact]
    public async Task A_row_brought_back_and_deleted_again_leaves_a_tombstone_again_and_undo_and_redo_of_that_delete_behave()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var row = Row(account, "2026-11-13", -1999);
        await FedAsync(app, account, null, row);
        await api.Ok(api.Delete($"/api/transactions/{(await StoredAsync(app, account, row.ImportId))!.Id}"));
        await FedAsync(app, account, [row.ImportId], row);

        var again = (await StoredAsync(app, account, row.ImportId))!;
        var step = (await api.Ok(api.Delete($"/api/transactions/{again.Id}"))).GetProperty("undoStepId").GetGuid();
        Assert.Equal([row.ImportId], await TombstonesAsync(app, account));
        Assert.Null(await StoredAsync(app, account, row.ImportId));

        await api.Ok(api.Post($"/api/undo-steps/{step}/undo", null));
        Assert.Equal(again.Id, (await StoredAsync(app, account, row.ImportId))!.Id);
        Assert.Empty(await TombstonesAsync(app, account));

        await api.Ok(api.Post($"/api/undo-steps/{step}/redo", null));
        Assert.Null(await StoredAsync(app, account, row.ImportId));
        Assert.Equal([row.ImportId], await TombstonesAsync(app, account));
    }

    [Fact]
    public async Task A_row_brought_back_is_matched_with_a_typed_row_as_a_new_row_is()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var row = Row(account, "2026-11-14", -3100);
        await FedAsync(app, account, null, row);
        await api.Ok(api.Delete($"/api/transactions/{(await StoredAsync(app, account, row.ImportId))!.Id}"));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-13", -3100);

        Assert.Equal([IngestStatus.Matched], await FedAsync(app, account, [row.ImportId], row));

        Assert.Equal(row.ImportId, (await MatchKit.RowAsync(app, typed))!.ImportId);
        Assert.Empty(await TombstonesAsync(app, account));
    }
}
