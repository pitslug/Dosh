using System.Text.Json.Nodes;
using Budgeting.Api.Assistant;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.BankFeed;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Assistant;

/// <summary>
/// Learning (docs/SPEC.md 4.42, "The mark"): a category the assistant chose teaches the payee nothing until a person has checked
/// it; one a person chose and the assistant only approved counts at once. Against <see cref="StubOpenfeed"/>. All names invented.
/// </summary>
public class AssistantLearningTests
{
    private const string Bank = "acct-assistant-learning";
    private const string Name = "Invented Learner";

    private static JsonObject Fed(string id, string posted)
    {
        var t = StubOpenfeed.Transaction(id, amount: "-12.34");
        t["postedDateTime"] = posted;
        t["merchantName"] = Name;
        return t;
    }

    private static async Task<(TestApi Api, Guid Account, Guid Connection)> StartAsync(BankFeedApp app)
    {
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        return (api, account, connection);
    }

    private static async Task PullAsync(BankFeedApp app, Guid connection, JsonObject row)
    {
        app.Openfeed.TransactionPages.Clear();
        app.Openfeed.TransactionPages.Add([row]);
        await PullKit.PullAsync(app, connection);
    }

    /// <summary>A confirmed payee with one bank row of <paramref name="category"/>, and the assistant's mark on it.</summary>
    private static async Task<(Guid Payee, AssistantMark Mark)> MarkedHistoryAsync(BankFeedApp app, Guid account, Guid category, bool waiting, bool gaveCategory)
    {
        var payee = new Payee { Name = Name };
        AssistantMark? mark = null;
        await app.DbIn(async db =>
        {
            db.Add(payee);
            db.Add(new PayeeName { PayeeId = payee.Id, Name = Name, NormalisedName = Payee.Normalise(Name) });
            var row = new Transaction
            {
                AccountId = account, Date = new DateOnly(2026, 10, 20), AmountCents = -1000, PayeeId = payee.Id, CategoryId = category, Memo = "",
                State = waiting ? TransactionState.Uncleared : TransactionState.Cleared, NeedsApproval = waiting,
                ImportId = "bank-feed:" + Guid.NewGuid().ToString("N"), CreatedAt = Budgeting.Api.Data.Timestamps.ToMicroseconds(DateTimeOffset.UtcNow),
            };
            db.Add(row);
            mark = AssistantMark.For(row, gaveCategory, approved: !waiting, AssistantMarkTests.On);
            db.Add(mark);
            await db.SaveChangesAsync();
        });
        return (payee.Id, mark!);
    }

    private static async Task<List<Guid?>> SuggestedAsync(TestApi api) =>
        (await api.Get("/api/payees?query=Invented%20Learner")).EnumerateArray().Single().GetProperty("usedCategories").EnumerateArray()
            .Select(u => u.GetProperty("categoryId").ValueKind == System.Text.Json.JsonValueKind.Null ? (Guid?)null : u.GetProperty("categoryId").GetGuid()).ToList();

    private static async Task<Transaction> FedRowAsync(BankFeedApp app, Guid account, string id) =>
        Assert.Single(await PullKit.RowsAsync(app, account), r => r.ImportId == Budgeting.Api.BankFeed.FeedRows.ImportIdFor(Bank, id));

    [Fact]
    public async Task A_category_the_assistant_chose_is_neither_suggested_nor_given_to_the_payees_next_row_until_it_is_checked()
    {
        await using var app = BankFeedApp.Start();
        var (api, account, connection) = await StartAsync(app);
        var groceries = await api.NewCategory(BudgetKit.Name("Groceries"));
        var (_, mark) = await MarkedHistoryAsync(app, account, groceries, waiting: true, gaveCategory: true);

        Assert.Empty(await SuggestedAsync(api));
        await PullAsync(app, connection, Fed("tx-1", "2026-11-02T01:00:00Z"));
        Assert.Null((await FedRowAsync(app, account, "tx-1")).CategoryId);

        await api.Ok(api.Post("/api/transactions/assistant-checked", new { markIds = new[] { mark.Id } }));
        Assert.Equal([groceries], await SuggestedAsync(api));
        await PullAsync(app, connection, Fed("tx-2", "2026-11-03T01:00:00Z"));
        Assert.Equal(groceries, (await FedRowAsync(app, account, "tx-2")).CategoryId);
    }

    [Fact]
    public async Task A_persons_own_category_that_the_assistant_only_approved_is_learned_at_once()
    {
        await using var app = BankFeedApp.Start();
        var (api, account, connection) = await StartAsync(app);
        var household = await api.NewCategory(BudgetKit.Name("Household"));
        await MarkedHistoryAsync(app, account, household, waiting: false, gaveCategory: false);

        Assert.Equal([household], await SuggestedAsync(api));
        await PullAsync(app, connection, Fed("tx-1", "2026-11-02T01:00:00Z"));
        Assert.Equal(household, (await FedRowAsync(app, account, "tx-1")).CategoryId);
    }
}
