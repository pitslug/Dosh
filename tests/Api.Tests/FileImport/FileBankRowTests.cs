using System.Net;
using Budgeting.Api.FileImport;
using Budgeting.Api.Tests.BankFeed;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.FileImport;

/// <summary>
/// A row from a bank file (<c>file:</c>, docs/SPEC.md 4.31) is a bank row as a bank feed row is (4.19): Merge takes it, marking
/// it not cleared puts it back to approve (4.20), and HTTP ingest refuses its prefix (4.5). All values are synthetic.
/// </summary>
public class FileBankRowTests
{
    private static string FileId(Guid account, string date, long cents, int occurrence = 1) =>
        FileRows.ImportIdFor(account, DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), cents, occurrence);

    /// <summary>A row stored as the file import stores one: waiting for approval, its import id a <c>file:</c> one.</summary>
    private static async Task<Guid> FileRowAsync(BankFeedApp app, Guid account, string date, long cents)
    {
        var row = ImportKit.Plain(account, FileId(account, date, cents), amountCents: cents, date: date, payeeName: "Invented File Shop");
        return (await ImportKit.AddAsync(app.Factory.Services, row)).TransactionId!.Value;
    }

    [Fact]
    public void A_file_rows_import_id_is_the_prefix_and_the_hash_of_account_date_amount_and_occurrence_each_on_its_own_line()
    {
        var account = Guid.Parse("0f1e2d3c-4b5a-4978-8695-a4b3c2d1e0f9");
        var text = "0f1e2d3c-4b5a-4978-8695-a4b3c2d1e0f9\n2026-11-12\n-4250\n2";
        var expected = "file:" + Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

        Assert.Equal(expected, FileRows.ImportIdFor(account, new DateOnly(2026, 11, 12), -4250, 2));
        Assert.NotEqual(expected, FileRows.ImportIdFor(account, new DateOnly(2026, 11, 12), -4250, 1));
    }

    [Fact]
    public async Task Http_ingest_refuses_an_import_id_kept_for_bank_files_and_imports_nothing()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);

        var response = await api.Post($"/api/ingest/accounts/{account}/transactions", new
        {
            source = "testbank",
            transactions = new object[]
            {
                new { importId = "plain-1", date = "2026-11-12", amountCents = -100 },
                new { importId = "file:forged", date = "2026-11-12", amountCents = -4250 },
            },
        });

        Assert.Equal("Transaction 2: import IDs starting file: are kept for bank file imports. Nothing was imported.",
            await TestApi.Problem(response, HttpStatusCode.BadRequest));
        Assert.DoesNotContain(await MatchKit.AllOnAsync(app, account), t => t.ImportId is not null);
    }

    [Fact]
    public async Task Merge_takes_a_file_row_as_the_bank_row()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-10", -4250);
        var bank = await FileRowAsync(app, account, "2026-11-12", -4250);

        await api.Ok(api.Post("/api/transactions/merge", new { bankId = bank, typedId = typed }));

        Assert.Null(await MatchKit.RowAsync(app, bank));
        var row = (await MatchKit.RowAsync(app, typed))!;
        Assert.Equal((FileId(account, "2026-11-12", -4250), new DateOnly(2026, 11, 12), true), (row.ImportId, row.Date, row.NeedsApproval));
        Assert.NotNull(await MatchKit.MatchOfAsync(app, typed));
        Assert.Equal(0, await MatchKit.TombstonesAsync(app, account));
    }

    [Fact]
    public async Task Marking_an_approved_file_row_not_cleared_makes_it_wait_for_approval()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var bank = await FileRowAsync(app, account, "2026-11-12", -4250);
        await api.Ok(api.Patch($"/api/transactions/{bank}", new { categoryId = await api.Spending(), approveIfReady = true }));
        Assert.Equal((TransactionState.Cleared, false), ((await MatchKit.RowAsync(app, bank))!.State, (await MatchKit.RowAsync(app, bank))!.NeedsApproval));

        await api.Ok(api.Patch($"/api/transactions/{bank}", new { cleared = false }));

        var row = (await MatchKit.RowAsync(app, bank))!;
        Assert.Equal((TransactionState.Uncleared, true), (row.State, row.NeedsApproval));
    }
}
