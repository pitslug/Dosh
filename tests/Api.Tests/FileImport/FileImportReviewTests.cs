using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Budgeting.Api.BankFeed;
using Budgeting.Api.FileImport;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.BankFeed;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.FileImport;

/// <summary>
/// Bank file import (docs/SPEC.md 4.31) where it meets Link, a racing payee, the multipart framing and the fixed buffer.
/// All values are synthetic.
/// </summary>
public class FileImportReviewTests
{
    private const string Bank = "acct-file-review";

    private const string Month =
        "13/11/2026,\"-12.50\",CORNER GROCER EXAMPLE\n" +
        "12/11/2026,\"+1500.00\",SALARY MADEUP PTY\n" +
        "11/11/2026,\"-4.20\",COFFEE PLACE EXAMPLE\n";

    private static readonly object Columns = new
    {
        hasHeadings = false, date = 0, amount = 1, description = 2, dateOrder = "dayMonthYear", reverseAmounts = false, width = 3,
    };

    private static async Task<(string Code, string Detail)> Refused(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        return (body.TryGetProperty("code", out var code) ? code.GetString()! : "", body.GetProperty("detail").GetString()!);
    }

    private static Task<HttpResponseMessage> Link(BankFeedApp app, Guid account, Guid connection) =>
        app.Keep(app.Client().PutAsJsonAsync($"/api/budgets/{TestHost.DefaultBudgetId}/accounts/{account}/bank-link",
            new { connectionId = connection, bankAccountId = Bank, startDate = "2026-11-01" }));

    private static void FeedTheMonth(BankFeedApp app) => app.Openfeed.TransactionPages.Add([
        MatchKit.Bank("tx-1", "2026-11-13", "-12.50"), MatchKit.Bank("tx-2", "2026-11-12", "1500.00"), MatchKit.Bank("tx-3", "2026-11-11", "-4.20")]);

    [Fact]
    public async Task Linking_an_account_that_holds_a_months_file_rows_takes_them_over_and_adds_no_duplicates()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        await FileKit.ImportAsync(api, account, Month, Columns);
        var files = (await MatchKit.AllOnAsync(app, account)).Where(t => t.ImportId is not null).ToList();
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, Bank);
        FeedTheMonth(app);

        var linked = await Link(app, account, connection);

        Assert.True(linked.IsSuccessStatusCode, await linked.Content.ReadAsStringAsync());
        var rows = (await MatchKit.AllOnAsync(app, account)).Where(t => t.ImportId is not null).ToList();
        Assert.Equal(files.Select(f => f.Id).OrderBy(i => i), rows.Select(r => r.Id).OrderBy(i => i));
        string[] feed = ["tx-1", "tx-2", "tx-3"];
        Assert.All(feed, tx => Assert.Contains(rows, r => r.ImportId == FeedRows.ImportIdFor(Bank, tx)));
    }

    [Fact]
    public async Task Link_waits_for_a_file_import_into_the_same_account_holding_its_gate()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, Bank);
        FeedTheMonth(app);
        var gates = app.Service<FileImportGates>();

        // The test holds the account's gate, as a file import does from its plan to its save.
        Task<HttpResponseMessage> linking;
        using (await gates.EnterAsync(account, CancellationToken.None))
        {
            linking = Link(app, account, connection);
            await WaitUntil(() => gates.Waiting(account) == 1 || linking.IsCompleted);
            Assert.False(linking.IsCompleted, "Link went on while the account's file import gate was held.");
        }
        var linked = await linking;
        Assert.True(linked.IsSuccessStatusCode, await linked.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_file_import_waits_for_another_holding_its_accounts_gate()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var preview = await FileKit.PreviewAsync(api, account, Month, Columns);
        var gates = app.Service<FileImportGates>();

        Task<HttpResponseMessage> importing;
        using (await gates.EnterAsync(account, CancellationToken.None))
        {
            importing = FileKit.SendAsync(api, account, Month, preview: false, Columns, preview.Str("planHash"));
            await WaitUntil(() => gates.Waiting(account) == 1 || importing.IsCompleted);
            Assert.False(importing.IsCompleted);
        }
        Assert.Equal(3, (await api.Ok(importing)).GetProperty("imported").GetInt32());
    }

    [Fact]
    public async Task A_file_import_into_a_linked_account_while_a_pull_holds_the_connection_is_409_busy()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        var preview = await FileKit.PreviewAsync(api, account, Month, Columns);

        Assert.True(app.Service<BankFeedLocks>().TryEnter(connection, out var release));
        try
        {
            var refused = await FileKit.SendAsync(api, account, Month, preview: false, Columns, preview.Str("planHash"));
            Assert.Equal((BankFeedConnectEndpoints.BusyCode, BankFeedConnectEndpoints.BusyText), await Refused(refused, HttpStatusCode.Conflict));
        }
        finally
        {
            release.Dispose();
        }
    }

    [Fact]
    public async Task A_payee_name_stored_by_another_writer_just_before_the_save_is_409_and_nothing_lands()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var other = await PullKit.AccountAsync(app);
        var preview = await FileKit.PreviewAsync(api, account, Month, Columns);
        var spending = await api.Spending();
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<PayeeName>().Any(e => e.State == EntityState.Added)
                && db.ChangeTracker.Entries<Budgeting.Api.Transactions.Transaction>().Any(e => e.Entity.ImportId?.StartsWith("file:") == true),
            async () => await api.CreateTransaction(new { accountId = other, date = "2026-11-02", amountCents = -100, payeeName = "SALARY MADEUP PTY", categoryId = spending }));

        var refused = await FileKit.SendAsync(api, account, Month, preview: false, Columns, preview.Str("planHash"));

        Assert.True(app.BeforeSave.Ran);
        Assert.Equal((BankFileCodes.Changed, FileImportService.ChangedText), await Refused(refused, HttpStatusCode.Conflict));
        Assert.DoesNotContain(await MatchKit.AllOnAsync(app, account), t => t.ImportId is not null);
    }

    [Fact]
    public async Task A_body_that_ends_before_its_closing_boundary_did_not_arrive_whole()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var content = new StringContent("--b1\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a.csv\"\r\n\r\n13/11/2026,-1.00,SHOP", Encoding.UTF8);
        content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("multipart/form-data; boundary=b1");

        var refused = await api.Client.PostAsync(api.Url($"/api/accounts/{account}/file-import/preview"), content);

        Assert.Equal((BankFileCodes.Unreadable, "The file did not arrive whole. Try again."), await Refused(refused, HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task A_part_whose_headers_are_too_long_is_malformed_multipart()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var content = new StringContent("--b1\r\nContent-Disposition: form-data; name=\"file\"\r\nX-Pad: " + new string('a', 8000) + "\r\n\r\nx\r\n--b1--\r\n", Encoding.UTF8);
        content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("multipart/form-data; boundary=b1");

        var refused = await api.Client.PostAsync(api.Url($"/api/accounts/{account}/file-import/preview"), content);

        Assert.Equal(("", "Send the file as multipart/form-data."), await Refused(refused, HttpStatusCode.BadRequest));
    }

    [Fact]
    public void The_servers_own_refusals_of_a_body_answer_in_their_own_words()
    {
        var tooLarge = FileImportService.FramingProblem(new BadHttpRequestException("too large", StatusCodes.Status413PayloadTooLarge));
        var cutOff = FileImportService.FramingProblem(new BadHttpRequestException("unexpected end", StatusCodes.Status400BadRequest));
        var malformed = FileImportService.FramingProblem(new InvalidDataException("bad"));

        Assert.Equal((BankFileCodes.TooLarge, "A file can be at most 5 MB."), (tooLarge.Code, tooLarge.Message));
        Assert.Equal((BankFileCodes.Unreadable, "The file did not arrive whole. Try again."), (cutOff.Code, cutOff.Message));
        Assert.Equal(((string?)null, "Send the file as multipart/form-data."), (malformed.Code, malformed.Message));
    }

    [Fact]
    public async Task The_server_stops_reading_a_file_soon_after_the_limit()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var source = new EndlessStream(50L * 1024 * 1024);
        // No length: the body is streamed, so only the server's own reading limits it.
        var body = new MultipartFormDataContent { { new StreamContent(source), "file", "big.csv" } };

        HttpResponseMessage? response = null;
        try
        {
            response = await api.Client.PostAsync(api.Url($"/api/accounts/{account}/file-import/preview"), body);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            // A client cut off once the server answered: the server's answer is what the bytes sent show.
        }

        if (response is not null) Assert.Equal(BankFileCodes.TooLarge, (await Refused(response, HttpStatusCode.BadRequest)).Code);
        Assert.True(source.BytesRead < BankFileReader.MaxBytes + 2L * 1024 * 1024, $"read {source.BytesRead} bytes");
    }

    private static async Task WaitUntil(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!done())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The condition never held.");
            await Task.Yield();
            await Task.Delay(5);
        }
    }

    /// <summary>A stream of <paramref name="length"/> bytes of the letter a, counting what has been read from it.</summary>
    private sealed class EndlessStream(long length) : Stream
    {
        private long _read;
        public long BytesRead => Interlocked.Read(ref _read);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - BytesRead);
            if (n <= 0) return 0;
            Array.Fill(buffer, (byte)'a', offset, n);
            Interlocked.Add(ref _read, n);
            return n;
        }
    }
}
