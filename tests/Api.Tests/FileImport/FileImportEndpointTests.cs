using System.Net;
using System.Text.Json;
using Budgeting.Api.FileImport;
using Budgeting.Api.Tests.BankFeed;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.FileImport;

/// <summary>
/// The bank file import's preview and import (docs/SPEC.md 4.31) through the API, with made-up files in the layouts the SPEC
/// describes. No real names, numbers or banks.
/// </summary>
public class FileImportEndpointTests
{
    /// <summary>An everyday account's export: no heading row, day/month/year, the amount quoted with its sign, the description last and unquoted.</summary>
    private const string Everyday =
        "13/11/2026,\"-12.50\",CORNER GROCER EXAMPLE, EXAMPLEVILLE\n" +
        "12/11/2026,\"+1500.00\",SALARY MADEUP PTY\n" +
        "11/11/2026,\"-4.20\",COFFEE PLACE EXAMPLE\n" +
        "10/11/2026,\"+0.00\",INTEREST\n";

    /// <summary>The same account's later export, overlapping the first by two days.</summary>
    private const string Later =
        "15/11/2026,\"-30.00\",BOOKSHOP EXAMPLE\n" +
        "13/11/2026,\"-12.50\",CORNER GROCER EXAMPLE, EXAMPLEVILLE\n" +
        "12/11/2026,\"+1500.00\",SALARY MADEUP PTY\n";

    /// <summary>The first export's days as OFX 2, describing them otherwise.</summary>
    private const string EverydayOfx =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?><?OFX OFXHEADER=\"200\" VERSION=\"211\"?>" +
        "<OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><CURDEF>AUD</CURDEF><BANKTRANLIST>" +
        "<STMTTRN><DTPOSTED>20261113000000</DTPOSTED><TRNAMT>-12.50</TRNAMT><NAME>CORNER GROCER</NAME><MEMO>EXAMPLEVILLE</MEMO></STMTTRN>" +
        "<STMTTRN><DTPOSTED>20261112000000</DTPOSTED><TRNAMT>1500.00</TRNAMT><NAME>SALARY</NAME></STMTTRN>" +
        "<STMTTRN><DTPOSTED>20261111000000</DTPOSTED><TRNAMT>-4.20</TRNAMT><MEMO>COFFEE PLACE</MEMO></STMTTRN>" +
        "</BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>";

    private static object Columns(bool reverse = false) => new
    {
        hasHeadings = false, date = 0, amount = 1, @out = (int?)null, @in = (int?)null, description = 2, note = (int?)null, dateOrder = "dayMonthYear",
        reverseAmounts = reverse, width = 3,
    };

    private static async Task<(string Code, string Detail)> Refused(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        return (body.TryGetProperty("code", out var code) ? code.GetString()! : "", body.GetProperty("detail").GetString()!);
    }

    private static async Task<List<Transaction>> RowsAsync(BankFeedApp app, Guid account) =>
        (await MatchKit.AllOnAsync(app, account)).Where(t => t.ImportId is not null).ToList();

    [Fact]
    public async Task A_first_import_guesses_the_columns_and_saves_them_and_a_later_one_uses_them_without_asking()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);

        var first = await FileKit.PreviewAsync(api, account, Everyday);
        Assert.Equal(("csv", true, 0, 1, 2), (first.Str("format"), first.GetProperty("columnsGuessed").GetBoolean(),
            first.GetProperty("columns").GetProperty("date").GetInt32(), first.GetProperty("columns").GetProperty("amount").GetInt32(),
            first.GetProperty("columns").GetProperty("description").GetInt32()));
        Assert.Equal("dayMonthYear", first.GetProperty("columns").Str("dateOrder"));
        var counts = first.GetProperty("counts");
        Assert.Equal((4, 3, 0, 0, 1, 0), (counts.GetProperty("rows").GetInt32(), counts.GetProperty("new").GetInt32(), counts.GetProperty("alreadyHere").GetInt32(),
            counts.GetProperty("deletedEarlier").GetInt32(), counts.GetProperty("skippedZero").GetInt32(), counts.GetProperty("skippedFeed").GetInt32()));
        Assert.Equal(("2026-11-11", "2026-11-13"), (first.Str("firstDate"), first.Str("lastDate")));
        Assert.Equal(4, first.GetProperty("firstLines").GetArrayLength());
        Assert.Equal("SALARY MADEUP PTY", first.GetProperty("firstLines")[1][2].GetString());
        Assert.False(string.IsNullOrEmpty(first.Str("planHash")));
        Assert.Empty(await RowsAsync(app, account)); // a preview writes nothing

        var imported = await api.Ok(FileKit.SendAsync(api, account, Everyday, preview: false, planHash: first.Str("planHash")));
        Assert.Equal((3, 0, 0, 0, 0, 1), (imported.GetProperty("imported").GetInt32(), imported.GetProperty("restored").GetInt32(),
            imported.GetProperty("matched").GetInt32(), imported.GetProperty("alreadyHere").GetInt32(), imported.GetProperty("skippedFeed").GetInt32(),
            imported.GetProperty("skippedZero").GetInt32()));
        var rows = await RowsAsync(app, account);
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal((TransactionState.Uncleared, true), (r.State, r.NeedsApproval)));
        Assert.All(rows, r => Assert.StartsWith(FileRows.ImportIdPrefix, r.ImportId));

        // The saved columns: reversed amounts saved by a later import are used by the next without being sent.
        await FileKit.ImportAsync(api, account, Later, Columns(reverse: true));
        var next = await FileKit.PreviewAsync(api, account, "16/11/2026,\"-1.00\",NEWSAGENT EXAMPLE\n");
        Assert.False(next.GetProperty("columnsGuessed").GetBoolean());
        Assert.True(next.GetProperty("columns").GetProperty("reverseAmounts").GetBoolean());
    }

    [Fact]
    public async Task An_overlapping_file_adds_only_its_new_rows_and_the_same_days_as_ofx_add_nothing()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        await FileKit.ImportAsync(api, account, Everyday);

        var again = await FileKit.PreviewAsync(api, account, Everyday);
        Assert.Equal((0, 3), (again.GetProperty("counts").GetProperty("new").GetInt32(), again.GetProperty("counts").GetProperty("alreadyHere").GetInt32()));

        var ofx = await FileKit.PreviewAsync(api, account, EverydayOfx);
        Assert.Equal(("ofx", JsonValueKind.Null), (ofx.Str("format"), ofx.GetProperty("columns").ValueKind));
        Assert.Equal((0, 3), (ofx.GetProperty("counts").GetProperty("new").GetInt32(), ofx.GetProperty("counts").GetProperty("alreadyHere").GetInt32()));

        var later = await FileKit.ImportAsync(api, account, Later);
        Assert.Equal((1, 2), (later.GetProperty("imported").GetInt32(), later.GetProperty("alreadyHere").GetInt32()));
        Assert.Equal(4, (await RowsAsync(app, account)).Count);
    }

    [Fact]
    public async Task A_deleted_row_stays_deleted_unless_the_import_brings_it_back()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        await FileKit.ImportAsync(api, account, Everyday);
        var coffee = (await RowsAsync(app, account)).Single(r => r.AmountCents == -420);
        await api.Ok(api.Delete($"/api/transactions/{coffee.Id}"));

        var preview = await FileKit.PreviewAsync(api, account, Everyday);
        Assert.Equal((0, 2, 1), (preview.GetProperty("counts").GetProperty("new").GetInt32(), preview.GetProperty("counts").GetProperty("alreadyHere").GetInt32(),
            preview.GetProperty("counts").GetProperty("deletedEarlier").GetInt32()));
        var listed = Assert.Single(preview.GetProperty("deleted").EnumerateArray());
        Assert.Equal(("2026-11-11", "COFFEE PLACE EXAMPLE", -420L), (listed.Str("date"), listed.Str("payeeText"), listed.Cents("amountCents")));

        var kept = await api.Ok(FileKit.SendAsync(api, account, Everyday, preview: false, planHash: preview.Str("planHash"), restoreDeleted: false));
        Assert.Equal((0, 0), (kept.GetProperty("imported").GetInt32(), kept.GetProperty("restored").GetInt32()));
        Assert.Equal([coffee.ImportId!], await FileKit.TombstonesAsync(app, account));

        var back = await api.Ok(FileKit.SendAsync(api, account, Everyday, preview: false, planHash: preview.Str("planHash"), restoreDeleted: true));
        Assert.Equal((0, 1), (back.GetProperty("imported").GetInt32(), back.GetProperty("restored").GetInt32()));
        Assert.Empty(await FileKit.TombstonesAsync(app, account));
        Assert.Single(await RowsAsync(app, account), r => r.ImportId == coffee.ImportId);
    }

    [Fact]
    public async Task A_payee_rule_decides_the_payee_and_the_payee_gives_its_category()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var food = await api.Spending();
        // A payee with history: a typed row far from the file's dates and of another amount, so nothing matches it.
        await api.CreateTransaction(new { accountId = account, date = "2026-10-01", amountCents = -9999, payeeName = "Corner Grocer", categoryId = food, cleared = true });
        var payee = (await api.Get("/api/payees?query=corner grocer")).EnumerateArray().Single().Id();
        await api.Ok(api.Post($"/api/payees/{payee}/rules", new { kind = "contains", text = "CORNER GROCER" }));

        await FileKit.ImportAsync(api, account, Everyday);

        var row = (await RowsAsync(app, account)).Single(r => r.AmountCents == -1250);
        Assert.Equal((payee, food), (row.PayeeId!.Value, row.CategoryId!.Value));
    }

    [Fact]
    public async Task A_row_matching_a_typed_row_joins_it()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-12", -1250);

        var result = await FileKit.ImportAsync(api, account, Everyday);

        Assert.Equal((2, 1), (result.GetProperty("imported").GetInt32(), result.GetProperty("matched").GetInt32()));
        var row = (await MatchKit.RowAsync(app, typed))!;
        Assert.Equal((FileRows.ImportIdFor(account, new DateOnly(2026, 11, 13), -1250, 1), new DateOnly(2026, 11, 13), true),
            (row.ImportId, row.Date, row.NeedsApproval));
        Assert.NotNull(await MatchKit.MatchOfAsync(app, typed));
    }

    [Fact]
    public async Task A_file_row_paid_to_a_card_becomes_a_payment()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var card = await api.CreateAccount(Budgets.BudgetKit.Name("Card"), "credit", -50000);
        await api.CreateTransaction(new { accountId = account, date = "2026-10-01", amountCents = -9999, payeeName = "CARD PAYMENT EXAMPLE", categoryId = await api.Spending(), cleared = true });
        var payee = (await api.Get("/api/payees?query=card payment example")).EnumerateArray().Single().Id();
        await api.Ok(api.Patch($"/api/payees/{payee}", new { paymentAccountId = card }));

        await FileKit.ImportAsync(api, account, "14/11/2026,\"-200.00\",CARD PAYMENT EXAMPLE\n", Columns());

        var paid = Assert.Single(await RowsAsync(app, account));
        Assert.Equal((card, -20000L, true), (paid.TransferAccountId!.Value, paid.AmountCents, paid.NeedsApproval));
        Assert.Single(await MatchKit.AllOnAsync(app, card), t => t.TransferAccountId == account && t.AmountCents == 20000);
    }

    [Fact]
    public async Task A_linked_account_skips_rows_its_bank_feed_already_brought()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, "acct-file-skip", newest: new DateOnly(2026, 11, 12));

        var preview = await FileKit.PreviewAsync(api, account, Everyday);
        Assert.Equal((1, 2, "2026-11-12"), (preview.GetProperty("counts").GetProperty("new").GetInt32(),
            preview.GetProperty("counts").GetProperty("skippedFeed").GetInt32(), preview.Str("feedThrough")));

        var result = await api.Ok(FileKit.SendAsync(api, account, Everyday, preview: false, planHash: preview.Str("planHash")));
        Assert.Equal((1, 2), (result.GetProperty("imported").GetInt32(), result.GetProperty("skippedFeed").GetInt32()));
        Assert.Equal(-1250, Assert.Single(await RowsAsync(app, account)).AmountCents);
    }

    [Fact]
    public async Task An_import_whose_plan_changed_since_the_preview_is_refused_and_writes_nothing()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var preview = await FileKit.PreviewAsync(api, account, Everyday);
        await api.Ok(FileKit.SendAsync(api, account, Everyday, preview: false, planHash: preview.Str("planHash")));

        var again = await FileKit.SendAsync(api, account, Everyday, preview: false, planHash: preview.Str("planHash"));

        Assert.Equal((BankFileCodes.Changed, "This account changed since the preview. Preview again."), await Refused(again, HttpStatusCode.Conflict));
        Assert.Equal(3, (await RowsAsync(app, account)).Count);
    }

    [Fact]
    public async Task Columns_that_do_not_read_answer_the_problem_with_no_plan_hash()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);

        var preview = await FileKit.PreviewAsync(api, account, Everyday, new
        {
            hasHeadings = false, date = 2, amount = 1, description = 0, dateOrder = "dayMonthYear", reverseAmounts = false, width = 3,
        });

        Assert.False(string.IsNullOrEmpty(preview.Str("columnsProblem")));
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("planHash").ValueKind);
        Assert.Equal(4, preview.GetProperty("firstLines").GetArrayLength());
    }

    [Fact]
    public async Task The_import_is_one_save_and_a_save_that_fails_in_the_database_leaves_nothing()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var preview = await FileKit.PreviewAsync(api, account, Everyday);
        // Another writer stores the account's columns just before the import's save: its insert of them fails in the database.
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<FileImportColumns>().Any(e => e.State == EntityState.Added),
            () => app.DbIn(async db =>
            {
                db.Add(new FileImportColumns { AccountId = account, DateColumn = 0, AmountColumn = 1, DescriptionColumn = 2, DateOrder = DateOrder.DayMonthYear, Width = 3 });
                await db.SaveChangesAsync();
            }));

        var refused = await FileKit.SendAsync(api, account, Everyday, preview: false, planHash: preview.Str("planHash"));

        Assert.True(app.BeforeSave.Ran);
        Assert.Equal((BankFileCodes.Changed, FileImportService.ChangedText), await Refused(refused, HttpStatusCode.Conflict));
        Assert.Empty(await RowsAsync(app, account));
        Assert.DoesNotContain((await MatchKit.AllOnAsync(app, account)), t => !t.IsStartingBalance);
    }

    [Fact]
    public async Task A_tracking_or_closed_account_takes_no_file()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var house = await api.CreateAccount(Budgets.BudgetKit.Name("House"), group: "tracking", openingCents: 100000, trackingKind: "property");
        var closed = await PullKit.AccountAsync(app);
        await MatchKit.SetAsync(app, (await MatchKit.AllOnAsync(app, closed)).Single().Id, t => t.AmountCents = 0);
        await api.Ok(api.Post($"/api/accounts/{closed}/close", null));

        Assert.Equal((BankFileCodes.AccountKind, "A bank file goes into a cash account, a card or a loan, not a tracking account."),
            await Refused(await FileKit.SendAsync(api, house, Everyday, preview: true), HttpStatusCode.BadRequest));
        Assert.Equal((BankFileCodes.AccountKind, "This account is closed. Reopen it before importing a file."),
            await Refused(await FileKit.SendAsync(api, closed, Everyday, preview: false, planHash: "x"), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task A_file_one_byte_over_5_mb_is_refused_as_too_large_and_one_of_exactly_5_mb_is_read()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var bytes = new byte[BankFileReader.MaxBytes + 1];
        Array.Fill(bytes, (byte)'a');

        Assert.Equal((BankFileCodes.TooLarge, "A file can be at most 5 MB."),
            await Refused(await FileKit.SendBytesAsync(api, account, bytes, preview: true), HttpStatusCode.BadRequest));
        // Exactly the limit is read (and refused by the reader for what it holds, not its size).
        var (code, _) = await Refused(await FileKit.SendBytesAsync(api, account, bytes[..BankFileReader.MaxBytes], preview: true), HttpStatusCode.BadRequest);
        Assert.NotEqual(BankFileCodes.TooLarge, code);
    }

    [Fact]
    public async Task The_readers_refusals_reach_the_person_with_their_codes()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);

        var (code, _) = await Refused(await FileKit.SendAsync(api, account, "just one column\nand another line\n", preview: true), HttpStatusCode.BadRequest);
        Assert.Equal(BankFileCodes.Unreadable, code);
        var usd = EverydayOfx.Replace("<CURDEF>AUD", "<CURDEF>USD", StringComparison.Ordinal);
        (code, _) = await Refused(await FileKit.SendAsync(api, account, usd, preview: true), HttpStatusCode.BadRequest);
        Assert.Equal(BankFileCodes.Currency, code);
    }

    [Fact]
    public async Task A_request_missing_what_it_needs_is_refused_in_plain_words()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var url = api.Url($"/api/accounts/{account}/file-import");

        Assert.Equal("Send the file as multipart/form-data.",
            (await Refused(await api.Client.PostAsync(url + "/preview", new StringContent("{}", System.Text.Encoding.UTF8, "application/json")), HttpStatusCode.BadRequest)).Detail);
        Assert.Equal("Choose a file to import.",
            (await Refused(await api.Client.PostAsync(url + "/preview", new MultipartFormDataContent { { new StringContent("x"), "planHash" } }), HttpStatusCode.BadRequest)).Detail);
        Assert.Equal("Preview the file first: planHash is required.",
            (await Refused(await FileKit.SendAsync(api, account, Everyday, preview: false), HttpStatusCode.BadRequest)).Detail);
        Assert.Equal("restoreDeleted must be true or false.",
            (await Refused(await api.Client.PostAsync(url, new MultipartFormDataContent
            {
                { new ByteArrayContent("x"u8.ToArray()), "file", "a.csv" }, { new StringContent("x"), "planHash" }, { new StringContent("yes"), "restoreDeleted" },
            }), HttpStatusCode.BadRequest)).Detail);
        Assert.Equal("The request has a part this import does not take, or a part twice.",
            (await Refused(await api.Client.PostAsync(url + "/preview", new MultipartFormDataContent
            {
                { new ByteArrayContent("x"u8.ToArray()), "file", "a.csv" }, { new StringContent("x"), "other" },
            }), HttpStatusCode.BadRequest)).Detail);
        Assert.Equal(Budgeting.Api.Logging.RequestLog.UnreadableDetail,
            (await Refused(await FileKit.SendAsync(api, account, Everyday, preview: true, columns: new { dateOrder = 7 }), HttpStatusCode.BadRequest)).Detail);
    }
}
