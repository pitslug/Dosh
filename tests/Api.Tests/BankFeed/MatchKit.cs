using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>Helpers for matching bank rows with typed ones (docs/SPEC.md 4.19). All names and figures are invented.</summary>
internal static class MatchKit
{
    /// <summary>A posted bank transaction on <paramref name="date"/> (yyyy-MM-dd), its time early in the UTC day so it reads as that date here.</summary>
    public static JsonObject Bank(string id, string date, string amount, string merchant = "Invented Grocer", string description = "INVENTED GROCER 42")
    {
        var t = StubOpenfeed.Transaction(id, amount: amount);
        t["postedDateTime"] = date + "T01:00:00Z";
        t["merchantName"] = merchant;
        t["description"] = description;
        return t;
    }

    /// <summary>A linked cash account and a working connection, with the stub answering <paramref name="rows"/> on every pull.</summary>
    public static async Task<(Guid Account, Guid Connection, Guid Link)> LinkedAsync(BankFeedApp app, string bankAccountId, params JsonObject[] rows)
    {
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, bankAccountId);
        if (rows.Length > 0) app.Openfeed.TransactionPages.Add([.. rows]);
        return (account, connection, link);
    }

    /// <summary>A row typed by hand, cleared, with a payee, a category and a memo.</summary>
    public static async Task<Guid> TypedAsync(TestApi api, Guid account, string date, long cents, string payee = "Typed Grocer", bool cleared = true, string memo = "typed memo") =>
        (await api.CreateTransaction(new { accountId = account, date, amountCents = cents, payeeName = payee, categoryId = await api.Spending(), memo, cleared })).Id();

    public static async Task<Transaction?> RowAsync(BankFeedApp app, Guid id)
    {
        Transaction? row = null;
        await app.Db(async db => row = await db.Set<Transaction>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(t => t.Id == id));
        return row;
    }

    public static async Task<List<Transaction>> AllOnAsync(BankFeedApp app, Guid account)
    {
        List<Transaction> rows = [];
        await app.Db(async db => rows = await db.Set<Transaction>().IgnoreQueryFilters().AsNoTracking().Where(t => t.AccountId == account).ToListAsync());
        return rows;
    }

    public static async Task<BankMatch?> MatchOfAsync(BankFeedApp app, Guid transactionId)
    {
        BankMatch? match = null;
        await app.Db(async db => match = await db.Set<BankMatch>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(m => m.TransactionId == transactionId));
        return match;
    }

    public static async Task<int> TombstonesAsync(BankFeedApp app, Guid account)
    {
        var count = 0;
        await app.Db(async db => count = await db.Set<ImportTombstone>().IgnoreQueryFilters().CountAsync(t => t.AccountId == account));
        return count;
    }

    /// <summary>Changes a stored row straight in the database, for shapes the API does not make (reconciled, balancing).</summary>
    public static Task SetAsync(BankFeedApp app, Guid id, Action<Transaction> change) => app.DbIn(async db =>
    {
        var row = await db.Set<Transaction>().IgnoreQueryFilters().SingleAsync(t => t.Id == id);
        change(row);
        await db.SaveChangesAsync();
    }, null);

    public static async Task<JsonElement> RegisterRowAsync(TestApi api, Guid account, Guid id) => await api.Transaction(account, id);

    public static string ImportIdOf(string bankAccountId, string transactionId) => FeedRows.ImportIdFor(bankAccountId, transactionId);
}
