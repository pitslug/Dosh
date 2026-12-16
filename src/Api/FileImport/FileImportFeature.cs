using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Auth;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Ingest;
using Budgeting.Api.Logging;
using Budgeting.Api.Transactions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Budgeting.Api.FileImport;

/// <summary>The preview's answer (docs/SPEC.md 4.31, "Preview and import"). <see cref="Format"/> is <c>csv</c> or <c>ofx</c>.</summary>
public sealed record FileImportPreview(
    string Format,
    CsvColumns? Columns,
    bool ColumnsGuessed,
    string? ColumnsProblem,
    IReadOnlyList<IReadOnlyList<string>> FirstLines,
    DateOnly? FirstDate,
    DateOnly? LastDate,
    FileImportCounts Counts,
    DateOnly? FeedThrough,
    IReadOnlyList<DeletedFileRow> Deleted,
    string? PlanHash);

/// <summary>
/// The import's answer: <see cref="Imported"/> new rows added, <see cref="Restored"/> rows deleted earlier brought back,
/// <see cref="Matched"/> rows of either kind that joined a typed row instead of being added (docs/SPEC.md 4.19).
/// </summary>
public sealed record FileImportResult(int Imported, int Restored, int Matched, int AlreadyHere, int SkippedFeed, int SkippedZero);

public sealed class FileImportFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<FileImportGates>();
        services.AddScoped<FileImportService>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("").AddEndpointFilter<ApiErrorFilter>();
        group.MapPost("/accounts/{id:guid}/file-import/preview",
            (Guid id, HttpContext http, FileImportService files, CancellationToken ct) => files.PreviewAsync(id, http, ct));
        group.MapPost("/accounts/{id:guid}/file-import",
            (Guid id, HttpContext http, FileImportService files, CancellationToken ct) => files.ImportAsync(id, http, ct));
    }
}

/// <summary>
/// One gate per account, so two imports into one account in this process run one after the other: the second then plans again
/// and, finding the account changed, answers <c>file_import_changed</c>. A singleton; an entry per account id that passed the
/// budget filter, so it is bounded by the accounts there are.
/// </summary>
public sealed class FileImportGates
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    private readonly ConcurrentDictionary<Guid, int> _waiting = new();

    public SemaphoreSlim For(Guid accountId) => _gates.GetOrAdd(accountId, _ => new SemaphoreSlim(1, 1));

    /// <summary>Takes the account's gate, waiting for it; dispose the answer to let it go.</summary>
    public async Task<IDisposable> EnterAsync(Guid accountId, CancellationToken ct)
    {
        var gate = For(accountId);
        _waiting.AddOrUpdate(accountId, 1, (_, n) => n + 1);
        try
        {
            await gate.WaitAsync(ct);
        }
        finally
        {
            _waiting.AddOrUpdate(accountId, 0, (_, n) => n - 1);
        }
        return new Held(gate);
    }

    /// <summary>How many are waiting for the account's gate now: for tests that hold it.</summary>
    internal int Waiting(Guid accountId) => _waiting.GetValueOrDefault(accountId);

    private sealed class Held(SemaphoreSlim gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) gate.Release();
        }
    }
}

/// <summary>
/// Bank file import (docs/SPEC.md 4.31): the preview reads and plans and writes nothing; the import reads and plans again, refuses a
/// plan whose hash differs, and writes every new row (and, when asked, the rows deleted earlier, their tombstones removed) through
/// the fed path (<see cref="IngestService.AddFedAsync"/>), and the CSV's columns, in one save. No undo step (4.14). The body is
/// multipart and read by hand: the file into a fixed buffer of <see cref="BankFileReader.MaxBytes"/> plus one byte, the other
/// parts into small fixed limits; nothing is bound or buffered whole. Neither the file's text nor anything taken from it is
/// logged; only the preview's <c>firstLines</c> and <c>deleted</c> go back, to the person who sent it.
/// </summary>
public sealed class FileImportService(AppDbContext db, IngestService ingest, BankFeedLocks locks, FileImportGates gates,
    IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json, ILoggerFactory loggers)
{
    public const string KindText = "A bank file goes into a cash account, a card or a loan, not a tracking account.";
    public const string ClosedText = "This account is closed. Reopen it before importing a file.";
    public const string TooLargeText = "A file can be at most 5 MB.";
    public const string ChangedText = "This account changed since the preview. Preview again.";
    public const string NotMultipartText = "Send the file as multipart/form-data.";
    public const string NoFileText = "Choose a file to import.";
    public const string HashRequiredText = "Preview the file first: planHash is required.";
    public const string RestoreText = "restoreDeleted must be true or false.";
    public const string PartText = "The request has a part this import does not take, or a part twice.";
    public const string PartTooLargeText = "A part of the request is too large.";
    public const string CutOffText = "The file did not arrive whole. Try again.";

    /// <summary>The most bytes a part other than the file may hold.</summary>
    public const int MaxPartBytes = 16 * 1024;

    /// <summary>The most bytes the parts other than the file and the multipart framing may add to a whole request.</summary>
    private const long MaxOverheadBytes = 64 * 1024;

    private readonly ILogger _logger = loggers.CreateLogger(AppEvents.FileImportCategory);

    /// <summary>What the request carried.</summary>
    private sealed record Parts(byte[] File, int Length, CsvColumns? Columns, string? PlanHash, bool? RestoreDeleted);

    public async Task<FileImportPreview> PreviewAsync(Guid accountId, HttpContext http, CancellationToken ct)
    {
        var account = await AccountAsync(accountId, ct);
        var parts = await ReadPartsAsync(http.Request, ct);
        var (read, plan) = await PlanAsync(account, parts, ct);
        return new FileImportPreview(read.Format == BankFileFormat.Ofx ? "ofx" : "csv", read.Columns, read.ColumnsGuessed, read.ColumnsProblem, read.FirstLines,
            plan.FirstDate, plan.LastDate, plan.Counts, plan.FeedThrough, plan.Deleted, plan.PlanHash);
    }

    public async Task<FileImportResult> ImportAsync(Guid accountId, HttpContext http, CancellationToken ct)
    {
        var account = await AccountAsync(accountId, ct);
        var parts = await ReadPartsAsync(http.Request, ct);
        if (string.IsNullOrWhiteSpace(parts.PlanHash)) throw ApiProblem.BadInput(HashRequiredText);
        var restore = parts.RestoreDeleted ?? false;

        // Lock order: the account's gate, then the connection's lock, which is only ever tried (TryEnter), never waited for. Link
        // and Move the start date hold the connection's lock and then wait for the gate; neither ever waits for what the other
        // holds while holding what the other waits for, so the two cannot deadlock.
        var gate = await gates.EnterAsync(account.Id, ct);
        try
        {
            // A linked account: the connection's lock is held from reading the newest posted date to the save, so no pull can land
            // between the plan and the rows (docs/SPEC.md 4.18 "Pulling").
            var connectionId = await db.Set<BankLink>().AsNoTracking().Where(l => l.AccountId == account.Id).Select(l => (Guid?)l.ConnectionId).SingleOrDefaultAsync(ct);
            IDisposable release = NoRelease.Instance;
            if (connectionId is Guid connection && !locks.TryEnter(connection, out release))
                throw ApiProblem.Conflict(BankFeedConnectEndpoints.BusyText, BankFeedConnectEndpoints.BusyCode);
            using (release)
            {
                var (read, plan) = await PlanAsync(account, parts, ct);
                if (plan.PlanHash is null || !string.Equals(plan.PlanHash, parts.PlanHash.Trim(), StringComparison.Ordinal))
                    throw ApiProblem.Conflict(ChangedText, BankFileCodes.Changed);
                var result = await WriteAsync(account, read, plan, restore, ct);
                AppEvents.FileImported(_logger, account.Id, read.Format == BankFileFormat.Ofx ? "ofx" : "csv", result.Imported, result.Restored, result.Matched,
                    result.AlreadyHere, result.SkippedFeed, result.SkippedZero, AuthPrincipal.UserId(http.User));
                return result;
            }
        }
        finally
        {
            gate.Dispose();
        }
    }

    /// <summary>The account through the budget filter: open, and of a kind that takes a bank feed (<see cref="BankLinking.TakesFeed"/>).</summary>
    private async Task<Account> AccountAsync(Guid id, CancellationToken ct)
    {
        var account = await db.Set<Account>().FindAsync([id], ct) ?? throw ApiProblem.NotFound($"There is no account with id {id}.");
        if (!BankLinking.TakesFeed(account.Group)) throw ApiProblem.BadInput(KindText, BankFileCodes.AccountKind);
        if (account.IsClosed) throw ApiProblem.BadInput(ClosedText, BankFileCodes.AccountKind);
        return account;
    }

    /// <summary>
    /// Reads the file, with the request's columns, else the account's saved ones, else none (the reader guesses), and plans it
    /// against the account's stored and deleted <c>file:</c> ids and, for a linked account, its newest posted date.
    /// </summary>
    private async Task<(BankFileRead Read, FileImportPlan Plan)> PlanAsync(Account account, Parts parts, CancellationToken ct)
    {
        var columns = parts.Columns
            ?? (await db.Set<FileImportColumns>().AsNoTracking().SingleOrDefaultAsync(c => c.AccountId == account.Id, ct))?.Read();
        var read = BankFileReader.Read(parts.File.AsSpan(0, parts.Length), columns);
        var stored = (await db.Set<Transaction>().Where(t => t.AccountId == account.Id && t.ImportId != null && t.ImportId.StartsWith(FileRows.ImportIdPrefix))
            .Select(t => t.ImportId!).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var tombstoned = (await db.Set<ImportTombstone>().Where(t => t.AccountId == account.Id && t.ImportId.StartsWith(FileRows.ImportIdPrefix))
            .Select(t => t.ImportId).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var newest = await db.Set<BankLink>().AsNoTracking().Where(l => l.AccountId == account.Id).Select(l => l.NewestPostedDate).SingleOrDefaultAsync(ct);
        return (read, FileImportPlanner.Plan(account.Id, read, stored, tombstoned, newest));
    }

    /// <summary>The planned rows through the fed path, the columns (CSV), and one save.</summary>
    private async Task<FileImportResult> WriteAsync(Account account, BankFileRead read, FileImportPlan plan, bool restore, CancellationToken ct)
    {
        var writing = plan.Rows.Where(r => r.Fate == FileRowFate.New || (restore && r.Fate == FileRowFate.DeletedEarlier)).ToList();
        var restoring = writing.Where(r => r.Fate == FileRowFate.DeletedEarlier).Select(r => r.ImportId).ToHashSet(StringComparer.Ordinal);
        var rows = writing.Select(r => new FeedRow(r.ImportId, r.Row.Date, r.Row.AmountCents, r.Row.PayeeText, r.Row.Memo)).ToList();
        int imported = 0, restored = 0, matched = 0;
        if (rows.Count > 0)
        {
            var known = await ingest.LoadFedLookupsAsync(account.Id, rows, ct, matchTyped: true, payments: true, bringBack: restoring);
            var createdAt = Timestamps.ToMicroseconds(DateTimeOffset.UtcNow);
            var order = 0;
            foreach (var row in rows)
            {
                switch (await ingest.AddFedAsync(account, row, createdAt.AddMicroseconds(order++), known))
                {
                    case IngestStatus.Created when restoring.Contains(row.ImportId): restored++; break;
                    case IngestStatus.Created: imported++; break;
                    case IngestStatus.Matched: matched++; break;
                }
            }
        }
        if (read.Format == BankFileFormat.Csv && read.Columns is { } columns)
        {
            var saved = await db.Set<FileImportColumns>().SingleOrDefaultAsync(c => c.AccountId == account.Id, ct);
            if (saved is null) db.Add(saved = new FileImportColumns { AccountId = account.Id });
            saved.Set(columns);
        }
        // The account's kind and closed state as read: a kind change or a close landing first fails the save (docs/SPEC.md 4.8).
        Account.HoldKind(db, account);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException e)
        {
            // A row the plan rested on changed meanwhile (the account, a typed row matched, a payment's account): nothing was saved.
            AppEvents.FileImportClashed(_logger, account.Id, e.GetType().Name);
            throw ApiProblem.Conflict(ChangedText, BankFileCodes.Changed);
        }
        catch (DbUpdateException e) when (IsRaced(e) || Import.ImportFeature.IsRacedUnique(e))
        {
            // Another writer stored one of these import ids, or the account's columns, first: nothing was saved.
            AppEvents.FileImportClashed(_logger, account.Id, e.GetType().Name);
            throw ApiProblem.Conflict(ChangedText, BankFileCodes.Changed);
        }
        return new FileImportResult(imported, restored, matched, plan.Counts.AlreadyHere, plan.Counts.SkippedFeed, plan.Counts.SkippedZero);
    }

    /// <summary>The refusal for a body whose framing did not read.</summary>
    internal static ApiProblem FramingProblem(Exception e) => e switch
    {
        // The server's own refusal of the body: too large for it, or the client stopped sending.
        BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => ApiProblem.BadInput(TooLargeText, BankFileCodes.TooLarge),
        BadHttpRequestException => ApiProblem.BadInput(CutOffText, BankFileCodes.Unreadable),
        // The multipart reader's refusal of framing it could not read (a part's headers past the limit, a bad line).
        InvalidDataException => ApiProblem.BadInput(NotMultipartText),
        // The body ended before the closing boundary.
        _ => ApiProblem.BadInput(CutOffText, BankFileCodes.Unreadable),
    };

    /// <summary>
    /// A unique index the import's own rows meet when another writer landed first: an import id on the account, or the account's
    /// columns. A payee name stored first is <see cref="Import.ImportFeature.IsRacedUnique"/>'s, asked beside this.
    /// </summary>
    private static bool IsRaced(DbUpdateException e)
    {
        for (Exception? x = e; x is not null; x = x.InnerException)
        {
            if (x is Npgsql.PostgresException { SqlState: "23505" } pg
                && pg.ConstraintName is "IX_Transactions_AccountId_ImportId" or "IX_FileImportColumns_AccountId") return true;
            if (x is Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 2067 } sqlite
                && (sqlite.Message.Contains("Transactions.AccountId, Transactions.ImportId", StringComparison.Ordinal)
                    || sqlite.Message.Contains("FileImportColumns.AccountId", StringComparison.Ordinal))) return true;
        }
        return false;
    }

    /// <summary>
    /// The multipart body, read part by part: <c>file</c> (required) into a fixed buffer one byte past the limit, and the small parts
    /// <c>columns</c> (JSON of <see cref="CsvColumns"/>, its choices as words), <c>planHash</c> and <c>restoreDeleted</c>. Any other
    /// part, or a part twice, is refused.
    /// </summary>
    private async Task<Parts> ReadPartsAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > BankFileReader.MaxBytes + MaxOverheadBytes) throw ApiProblem.BadInput(TooLargeText, BankFileCodes.TooLarge);
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type) || !type.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(type.Boundary).Value is not { Length: > 0 and <= 200 } boundary)
            throw ApiProblem.BadInput(NotMultipartText);

        var reader = new MultipartReader(boundary, request.Body) { HeadersCountLimit = 8, HeadersLengthLimit = 4 * 1024 };
        byte[]? file = null;
        var length = 0;
        string? columnsText = null, planHash = null, restoreText = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            while (await reader.ReadNextSectionAsync(ct) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase)
                    || HeaderUtilities.RemoveQuotes(disposition.Name).Value is not { } name || !seen.Add(name))
                    throw ApiProblem.BadInput(PartText);
                switch (name)
                {
                    case "file":
                        file = new byte[BankFileReader.MaxBytes + 1];
                        length = await FillAsync(section.Body, file, ct);
                        if (length > BankFileReader.MaxBytes) throw ApiProblem.BadInput(TooLargeText, BankFileCodes.TooLarge);
                        break;
                    case "columns": columnsText = await SmallAsync(section.Body, ct); break;
                    case "planHash": planHash = await SmallAsync(section.Body, ct); break;
                    case "restoreDeleted": restoreText = await SmallAsync(section.Body, ct); break;
                    default: throw ApiProblem.BadInput(PartText);
                }
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            // Framing that does not read, or a body that did not arrive whole (BadHttpRequestException is an IOException). Its
            // message is never shown.
            throw FramingProblem(e);
        }
        if (file is null) throw ApiProblem.BadInput(NoFileText);

        bool? restore = restoreText?.Trim() switch
        {
            null => null,
            "true" => true,
            "false" => false,
            _ => throw ApiProblem.BadInput(RestoreText),
        };
        return new Parts(file, length, ReadColumns(columnsText), planHash, restore);
    }

    /// <summary>The columns part, read with the API's own JSON options (choices as words); empty or <c>null</c> is none.</summary>
    private CsvColumns? ReadColumns(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return JsonSerializer.Deserialize<CsvColumns>(text, json.Value.SerializerOptions);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException)
        {
            throw ApiProblem.BadInput(RequestLog.UnreadableDetail);
        }
    }

    /// <summary>Reads into <paramref name="buffer"/> until it is full or the part ends; answers the bytes read.</summary>
    private static async Task<int> FillAsync(Stream body, byte[] buffer, CancellationToken ct)
    {
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await body.ReadAsync(buffer.AsMemory(length), ct);
            if (read == 0) break;
            length += read;
        }
        return length;
    }

    private static async Task<string> SmallAsync(Stream body, CancellationToken ct)
    {
        var buffer = new byte[MaxPartBytes + 1];
        var length = await FillAsync(body, buffer, ct);
        if (length > MaxPartBytes) throw ApiProblem.BadInput(PartTooLargeText);
        return Encoding.UTF8.GetString(buffer, 0, length);
    }

    private sealed class NoRelease : IDisposable
    {
        public static readonly NoRelease Instance = new();
        public void Dispose() { }
    }
}
