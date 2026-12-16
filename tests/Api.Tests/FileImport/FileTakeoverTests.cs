using System.Text.Json.Nodes;
using Budgeting.Api.Tests.BankFeed;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.FileImport;

/// <summary>
/// The bank feed taking over a bank file's row (docs/SPEC.md 4.31, "An account with a bank feed"): a bank feed row that arrives
/// looks for a <c>file:</c> row on its account with exactly its amount, within 3 days either way, the two each other's nearest;
/// the file row takes the feed row's import id and keeps everything else, nothing is added and no match record is kept. Against
/// <see cref="StubOpenfeed"/>. All values are synthetic.
/// </summary>
public class FileTakeoverTests
{
    private const string Bank = "acct-file-takeover";

    [Theory]
    [InlineData(-3, true)]
    [InlineData(3, true)]
    [InlineData(0, true)]
    [InlineData(-4, false)]
    [InlineData(4, false)]
    public async Task A_feed_row_takes_over_a_file_row_of_its_amount_dated_within_3_days_either_way(int fileOffset, bool takenOver)
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var fileDate = new DateOnly(2026, 11, 12).AddDays(fileOffset).ToString("yyyy-MM-dd");
        var file = Assert.Single(await FileKit.StoreAsync(app, account, FileKit.Row(account, fileDate, -4250, payee: "Invented File Shop")));
        await api.Ok(api.Patch($"/api/transactions/{file.Id}", new { categoryId = await api.Spending(), memo = "kept memo" }));
        var before = (await MatchKit.RowAsync(app, file.Id))!;

        var summary = await PullKit.PullAsync(app, connection);

        var rows = await MatchKit.AllOnAsync(app, account);
        var feedId = MatchKit.ImportIdOf(Bank, "tx-1");
        if (takenOver)
        {
            Assert.Equal((1, 0, 0), (summary.Links[link].FromFile, summary.Links[link].Created, summary.Links[link].Matched));
            var after = (await MatchKit.RowAsync(app, file.Id))!;
            Assert.Equal(feedId, after.ImportId);
            // Everything else kept: date, payee, category, memo, state, approval.
            Assert.Equal((before.Date, before.PayeeId, before.CategoryId, before.Memo, before.State, before.NeedsApproval, before.AmountCents),
                (after.Date, after.PayeeId, after.CategoryId, after.Memo, after.State, after.NeedsApproval, after.AmountCents));
            Assert.DoesNotContain(rows, t => t.Id != file.Id && t.ImportId is not null);
            Assert.Null(await MatchKit.MatchOfAsync(app, file.Id));
        }
        else
        {
            Assert.Equal((0, 1), (summary.Links[link].FromFile, summary.Links[link].Created));
            Assert.Equal(before.ImportId, (await MatchKit.RowAsync(app, file.Id))!.ImportId);
            Assert.Single(rows, t => t.ImportId == feedId);
        }
    }

    [Fact]
    public async Task A_feed_row_equally_near_two_file_rows_takes_over_neither()
    {
        await using var app = BankFeedApp.Start();
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var files = await FileKit.StoreAsync(app, account, FileKit.Row(account, "2026-11-10", -4250), FileKit.Row(account, "2026-11-14", -4250));

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal((0, 1), (summary.Links[link].FromFile, summary.Links[link].Created));
        foreach (var file in files) Assert.Equal(file.ImportId, (await MatchKit.RowAsync(app, file.Id))!.ImportId);
    }

    [Fact]
    public async Task A_file_row_equally_near_two_feed_rows_is_taken_over_by_neither()
    {
        await using var app = BankFeedApp.Start();
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank,
            MatchKit.Bank("tx-1", "2026-11-10", "-42.50"), MatchKit.Bank("tx-2", "2026-11-14", "-42.50"));
        var file = Assert.Single(await FileKit.StoreAsync(app, account, FileKit.Row(account, "2026-11-12", -4250)));

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal((0, 2), (summary.Links[link].FromFile, summary.Links[link].Created));
        Assert.Equal(file.ImportId, (await MatchKit.RowAsync(app, file.Id))!.ImportId);
    }

    [Fact]
    public async Task A_file_row_of_another_amount_is_not_taken_over()
    {
        await using var app = BankFeedApp.Start();
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var file = Assert.Single(await FileKit.StoreAsync(app, account, FileKit.Row(account, "2026-11-12", -4251)));

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal((0, 1), (summary.Links[link].FromFile, summary.Links[link].Created));
        Assert.Equal(file.ImportId, (await MatchKit.RowAsync(app, file.Id))!.ImportId);
    }

    [Fact]
    public async Task Taking_over_a_file_row_comes_before_matching_a_typed_row()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        // The file row first, so its import matched nothing; the typed row, typed later, is nearer the feed row than the file row.
        var file = Assert.Single(await FileKit.StoreAsync(app, account, FileKit.Row(account, "2026-11-13", -4250)));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-12", -4250);

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal((1, 0), (summary.Links[link].FromFile, summary.Links[link].Matched));
        Assert.Equal(MatchKit.ImportIdOf(Bank, "tx-1"), (await MatchKit.RowAsync(app, file.Id))!.ImportId);
        Assert.Null((await MatchKit.RowAsync(app, typed))!.ImportId);
    }

    [Fact]
    public async Task A_reconciled_file_row_is_taken_over_and_changes_only_its_import_id()
    {
        await using var app = BankFeedApp.Start();
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var file = Assert.Single(await FileKit.StoreAsync(app, account, FileKit.Row(account, "2026-11-11", -4250)));
        await MatchKit.SetAsync(app, file.Id, t => { t.State = TransactionState.Reconciled; t.NeedsApproval = false; });
        var before = (await MatchKit.RowAsync(app, file.Id))!;

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal(1, summary.Links[link].FromFile);
        var after = (await MatchKit.RowAsync(app, file.Id))!;
        Assert.Equal(MatchKit.ImportIdOf(Bank, "tx-1"), after.ImportId);
        Assert.Equal((before.Date, before.AmountCents, before.PayeeId, before.CategoryId, before.Memo, before.State, before.NeedsApproval, before.TransferAccountId),
            (after.Date, after.AmountCents, after.PayeeId, after.CategoryId, after.Memo, after.State, after.NeedsApproval, after.TransferAccountId));
    }

    [Fact]
    public async Task A_typed_row_holding_a_file_rows_id_is_taken_over_and_keeps_its_match_record()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-11", -4250);
        // The file's row joins the typed row (docs/SPEC.md 4.19): the typed row holds the file: id and a match record.
        var held = Assert.Single(await FileKit.StoreAsync(app, account, FileKit.Row(account, "2026-11-12", -4250)));
        Assert.Equal(typed, held.Id);
        var before = (await MatchKit.RowAsync(app, typed))!;
        var match = (await MatchKit.MatchOfAsync(app, typed))!;

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal((1, 0, 0), (summary.Links[link].FromFile, summary.Links[link].Created, summary.Links[link].Matched));
        var after = (await MatchKit.RowAsync(app, typed))!;
        Assert.Equal(MatchKit.ImportIdOf(Bank, "tx-1"), after.ImportId);
        Assert.Equal((before.Date, before.AmountCents, before.PayeeId, before.CategoryId, before.Memo, before.State, before.NeedsApproval),
            (after.Date, after.AmountCents, after.PayeeId, after.CategoryId, after.Memo, after.State, after.NeedsApproval));
        var kept = (await MatchKit.MatchOfAsync(app, typed))!;
        Assert.Equal((match.Id, match.TypedDate, match.BankDate, match.BankAmountCents, match.BankPayeeName), (kept.Id, kept.TypedDate, kept.BankDate, kept.BankAmountCents, kept.BankPayeeName));
        Assert.Single(await MatchKit.AllOnAsync(app, account), t => t.ImportId is not null);
    }

    [Fact]
    public async Task A_file_row_taken_over_is_not_taken_over_again()
    {
        await using var app = BankFeedApp.Start();
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var file = Assert.Single(await FileKit.StoreAsync(app, account, FileKit.Row(account, "2026-11-12", -4250)));
        await PullKit.PullAsync(app, connection);
        app.Openfeed.TransactionPages.Clear();
        app.Openfeed.TransactionPages.Add([MatchKit.Bank("tx-1", "2026-11-12", "-42.50"), MatchKit.Bank("tx-2", "2026-11-13", "-42.50")]);

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal((0, 1, 1), (summary.Links[link].FromFile, summary.Links[link].Created, summary.Links[link].AlreadyIn));
        Assert.Equal(MatchKit.ImportIdOf(Bank, "tx-1"), (await MatchKit.RowAsync(app, file.Id))!.ImportId);
    }

    [Fact]
    public async Task A_pulls_database_reads_do_not_grow_with_the_file_rows_it_takes_over()
    {
        await using var app = BankFeedApp.Start();
        async Task<int> CountAsync(int rows, string grant)
        {
            var account = await PullKit.AccountAsync(app);
            var connection = await PullKit.SeedConnectionAsync(app, grant: grant);
            var bank = "acct-file-cost-" + rows;
            await PullKit.LinkAsync(app, connection, account, bank);
            var page = new List<JsonObject>();
            var files = new List<Budgeting.Api.BankFeed.FeedRow>();
            // Every row an amount of its own; every other row has a file row to take over.
            for (var i = 0; i < rows; i++)
            {
                var cents = -(1000 + i);
                page.Add(MatchKit.Bank($"{bank}-{i}", "2026-11-12", (cents / 100m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), $"Merchant {bank} {i}"));
                if (i % 2 == 0) files.Add(FileKit.Row(account, "2026-11-11", cents, payee: $"File {bank} {i}"));
            }
            await FileKit.StoreAsync(app, account, [.. files]);
            app.Openfeed.TransactionPages.Clear();
            app.Openfeed.TransactionPages.Add(page);
            app.Queries.Start();
            var summary = await PullKit.PullAsync(app, connection);
            var reads = app.Queries.Reads;
            app.Queries.On = false;
            var counts = Assert.Single(summary.Links).Value;
            Assert.Equal((rows / 2, rows / 2), (counts.FromFile, counts.Created));
            return reads;
        }

        var few = await CountAsync(12, "11111111-2222-4333-8444-555555555555");
        var many = await CountAsync(120, "22222222-3333-4444-8555-666666666666");

        Assert.Equal(few, many);
    }
}
