using System.Globalization;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Data;
using Budgeting.Api.FileImport;
using Budgeting.Api.Ingest;
using Budgeting.Api.Tests.BankFeed;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using AccountRow = Budgeting.Api.Accounts.Account;

namespace Budgeting.Api.Tests.FileImport;

/// <summary>Helpers for bank file rows (docs/SPEC.md 4.31). All names and figures are invented.</summary>
internal static class FileKit
{
    public static DateOnly Day(string date) => DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>A bank file's row as the import hands it to the fed path: its <c>file:</c> import id for the first of its date and amount.</summary>
    public static FeedRow Row(Guid account, string date, long cents, string payee = "Invented File Shop", int occurrence = 1) =>
        new(FileRows.ImportIdFor(account, Day(date), cents, occurrence), Day(date), cents, payee, null);

    /// <summary>The rows through the fed path in one unit of work and one save, as the import writes them.</summary>
    public static async Task<List<IngestStatus>> FedAsync(BankFeedApp app, Guid account, IReadOnlyCollection<string>? bringBack, params FeedRow[] rows)
    {
        var statuses = new List<IngestStatus>();
        await using var scope = app.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(TestHost.DefaultBudgetId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ingest = scope.ServiceProvider.GetRequiredService<IngestService>();
        var target = await db.Set<AccountRow>().SingleAsync(a => a.Id == account);
        var known = await ingest.LoadFedLookupsAsync(account, rows, CancellationToken.None, matchTyped: true, payments: true, bringBack: bringBack);
        var order = 0;
        foreach (var row in rows) statuses.Add(await ingest.AddFedAsync(target, row, DateTimeOffset.UtcNow.AddMicroseconds(order++), known));
        await db.SaveChangesAsync();
        return statuses;
    }

    /// <summary>File rows stored as the import stores them: the stored rows, in the order given.</summary>
    public static async Task<List<Transaction>> StoreAsync(BankFeedApp app, Guid account, params FeedRow[] rows)
    {
        await FedAsync(app, account, null, rows);
        var all = await MatchKit.AllOnAsync(app, account);
        return rows.Select(r => all.Single(t => t.ImportId == r.ImportId)).ToList();
    }

    public static async Task<List<string>> TombstonesAsync(BankFeedApp app, Guid account)
    {
        List<string> ids = [];
        await app.Db(async db => ids = await db.Set<ImportTombstone>().IgnoreQueryFilters().Where(t => t.AccountId == account).Select(t => t.ImportId).ToListAsync());
        return ids;
    }

    public static async Task<Transaction?> StoredAsync(BankFeedApp app, Guid account, string importId) =>
        (await MatchKit.AllOnAsync(app, account)).SingleOrDefault(t => t.ImportId == importId);

    /// <summary>
    /// Sends a bank file to <c>/accounts/{id}/file-import</c> (or its preview) as the web client does: multipart, the file and, when
    /// given, the columns (JSON, choices as words), the plan hash and the restore choice.
    /// </summary>
    public static Task<HttpResponseMessage> SendAsync(TestApi api, Guid account, string file, bool preview, object? columns = null, string? planHash = null,
        bool? restoreDeleted = null) => SendBytesAsync(api, account, System.Text.Encoding.UTF8.GetBytes(file), preview, columns, planHash, restoreDeleted);

    public static Task<HttpResponseMessage> SendBytesAsync(TestApi api, Guid account, byte[] file, bool preview, object? columns = null, string? planHash = null,
        bool? restoreDeleted = null)
    {
        var body = new MultipartFormDataContent { { new ByteArrayContent(file), "file", "export.csv" } };
        if (columns is not null) body.Add(new StringContent(System.Text.Json.JsonSerializer.Serialize(columns)), "columns");
        if (planHash is not null) body.Add(new StringContent(planHash), "planHash");
        if (restoreDeleted is not null) body.Add(new StringContent(restoreDeleted.Value ? "true" : "false"), "restoreDeleted");
        return api.Client.PostAsync(api.Url($"/api/accounts/{account}/file-import" + (preview ? "/preview" : "")), body);
    }

    public static async Task<System.Text.Json.JsonElement> PreviewAsync(TestApi api, Guid account, string file, object? columns = null) =>
        await api.Ok(SendAsync(api, account, file, preview: true, columns));

    /// <summary>Previews, then imports with the preview's hash.</summary>
    public static async Task<System.Text.Json.JsonElement> ImportAsync(TestApi api, Guid account, string file, object? columns = null, bool? restoreDeleted = null)
    {
        var preview = await PreviewAsync(api, account, file, columns);
        return await api.Ok(SendAsync(api, account, file, preview: false, columns, preview.Str("planHash"), restoreDeleted));
    }
}
