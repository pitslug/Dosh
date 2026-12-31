using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Auth;
using Budgeting.Api.Budgets;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Budgets;

/// <summary>Deleting a whole budget (docs/SPEC.md 4.10), with budget figures on a fixed date.</summary>
public class BudgetDeletionTests
{
    private const string Today = "2026-11-15";

    private static Task<HttpResponseMessage> DeleteBudget(HttpClient client, Guid id, string? confirmName, string? currentPassword) =>
        client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/budgets/{id}") { Content = JsonContent.Create(new { confirmName, currentPassword }) });

    /// <summary>
    /// Every awkward shape: a split, a line item, a transfer, a loan with an offset account and its repayment bill, a
    /// tombstone, a valuation, a reconciled row, an allocation, a need and a payee with an other name. Returns the everyday account.
    /// </summary>
    private static async Task<Guid> PopulateAsync(TestApi api, IServiceProvider services)
    {
        var everyday = await api.CreateAccount("Everyday", openingCents: 300000);
        var saver = await api.CreateAccount("Saver", openingCents: 50000);
        var mortgage = await api.CreateAccount("Mortgage", group: "loan", openingCents: -20000000, loan: new
        {
            rateBasisPoints = 550, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01", offsetAccountId = saver,
        });
        // A loan simulator scenario (4.27) started from the loan: budget data, removed before the account it names.
        await api.Ok(api.Post("/api/loan-scenarios", new
        {
            name = "Mortgage", accountId = mortgage,
            inputs = new { balanceCents = 20000000, rateBasisPoints = 550, frequency = "monthly", startDate = "2026-11-15", termMonths = 300 },
        }));
        var house = await api.CreateAccount("House", group: "tracking", openingCents: 60000000, trackingKind: "property");
        await api.Ok(api.Post($"/api/accounts/{house}/valuations", new { date = "2026-11-10", amountCents = 61000000 }));

        var group = await api.CreateGroup("Living");
        var food = await api.CreateCategory(group, "Food");
        var household = await api.CreateCategory(group, "Household");
        var cleaning = await api.CreateCategory(group, "Cleaning", parentId: household);
        await api.Ok(api.Put($"/api/categories/{food}/need", new { kind = "monthly", amountCents = 60000 }));
        // A monthly buffer: a flag on its category row, removed with the row.
        var buffer = await api.CreateCategory(group, "Buffer");
        await api.Ok(api.Patch($"/api/categories/{buffer}", new { isMonthlyBuffer = true }));

        await api.CreateTransaction(new { accountId = everyday, date = "2026-11-02", amountCents = 400000, isIncome = true, cleared = true });
        await api.CreateTransaction(new
        {
            accountId = everyday, date = "2026-11-03", amountCents = -9000, payeeName = "Corner Shop",
            splits = new[] { new { categoryId = food, amountCents = -6000 }, new { categoryId = cleaning, amountCents = -3000 } },
        });
        // A payee with an other name, so the budget holds more than one name row per payee.
        var corner = (await api.Get("/api/payees?query=corner")).EnumerateArray().Single().Id();
        await api.Ok(api.Patch($"/api/payees/{corner}", new { name = "Corner Store" }));
        // A payee set to pay a card (4.24) names an account, so it is removed before it.
        var card = await api.CreateAccount("Card", "credit", -1000);
        await api.Ok(api.Patch($"/api/payees/{corner}", new { paymentAccountId = card }));
        // A payee rule (4.12, "Payee rules"): budget data, removed with the budget.
        await api.Ok(api.Post($"/api/payees/{corner}/rules", new { kind = "contains", text = "CORNER" }));
        await api.CreateTransaction(new { accountId = everyday, date = "2026-11-04", amountCents = -20000, transferAccountId = saver });
        await api.Ok(api.Put($"/api/budget/2026-11/categories/{food}", new { allocatedCents = 50000 }));

        var imported = (await api.Ingest(everyday, new { importId = "del:1", date = "2026-11-06", amountCents = -1500, payeeName = "Bakery" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await api.Delete($"/api/transactions/{imported}")).StatusCode);
        // A bank match (4.19): budget data, removed with the budget.
        var typed = (await api.CreateTransaction(new { accountId = everyday, date = "2026-11-07", amountCents = -2500, payeeName = "Corner Store", categoryId = food })).Id();
        // The bank row is stored as an importer stores one (HTTP ingest refuses a bank-feed: import id).
        var fed = (await Ingest.ImportKit.AddAsync(services, Ingest.ImportKit.Plain(everyday, "bank-feed:del-2", date: "2026-11-07", payeeName: "Corner"),
            budgetId: api.BudgetId)).TransactionId!.Value;
        await api.Ok(api.Post("/api/transactions/merge", new { bankId = fed, typedId = typed }));
        // The assistant's mark (4.42): budget data, removed with the budget (seeded here: only the assistant's tools write one).
        await TestHost.InBudgetAsync(services, async db =>
        {
            var marked = await db.Set<Transaction>().SingleAsync(t => t.Id == typed);
            db.Add(Budgeting.Api.Assistant.AssistantMark.For(marked, gaveCategory: false, approved: true, new DateOnly(2026, 11, 7)));
            await db.SaveChangesAsync();
        }, api.BudgetId);

        // A bank file import (4.31): its saved columns are budget data, removed before the account they belong to.
        await FileImport.FileKit.ImportAsync(api, everyday, "08/11/2026,\"-3.00\",NEWSAGENT EXAMPLE\n", new
        {
            hasHeadings = false, date = 0, amount = 1, description = 2, dateOrder = "dayMonthYear", reverseAmounts = false, width = 3,
        });

        var cleared = (await api.Account(everyday)).Cents("clearedBalanceCents");
        var reconciled = await api.Ok(api.Post($"/api/accounts/{everyday}/reconcile", new { bankBalanceCents = cleared, addBalancingTransaction = false }));
        Assert.True(reconciled.GetProperty("reconciled").GetBoolean());
        return everyday;
    }

    /// <summary>Budget A's figures, balances, payees and rows as seen through its own routes.</summary>
    private static async Task<string> FiguresAsync(TestApi api, Guid everyday) => string.Join("\n",
        (await api.Get("/api/budget/2026-11")).GetRawText(),
        (await api.Get("/api/budget/2026-12")).GetRawText(),
        (await api.Get("/api/accounts")).GetRawText(),
        (await api.Get($"/api/accounts/{everyday}/transactions")).GetRawText(),
        (await api.Get("/api/payees")).GetRawText(),
        (await api.Get("/api/scheduled-items")).GetRawText());

    private static async Task<bool> AnyRowOfAsync(FixedDateApp app, Guid budgetId)
    {
        var any = false;
        await app.WithDbAsync(async db =>
        {
            async Task Check<T>() where T : class, IBudgetOwned => any |= await db.Set<T>().IgnoreQueryFilters().AnyAsync(e => e.BudgetId == budgetId);
            await Check<Account>();
            await Check<LoanTerms>();
            await Check<LoanRate>();
            await Check<Valuation>();
            await Check<Reconciliation>();
            await Check<CategoryGroup>();
            await Check<Category>();
            await Check<Allocation>();
            await Check<Need>();
            await Check<Payee>();
            await Check<PayeeName>();
            await Check<PayeeRule>();
            await Check<ScheduledItem>();
            await Check<Transaction>();
            await Check<ImportTombstone>();
            await Check<Budgeting.Api.Undo.UndoStep>();
            await Check<Budgeting.Api.Budget.AllocationChange>();
            await Check<CategoryAlias>();
            await Check<NeedSnooze>();
            await Check<Budgeting.Api.BankFeed.BankConnection>();
            await Check<Budgeting.Api.BankFeed.BankLink>();
            await Check<Budgeting.Api.BankFeed.BankFeedStart>();
            await Check<Budgeting.Api.BankFeed.BankMatch>();
            await Check<Budgeting.Api.LoanSimulator.LoanScenario>();
            await Check<Budgeting.Api.FileImport.FileImportColumns>();
            await Check<Budgeting.Api.Assistant.AssistantMark>();
        });
        return any;
    }

    [Fact]
    public async Task Deleting_a_budget_removes_every_row_it_holds_and_leaves_the_other_budget_unchanged()
    {
        using var app = new FixedDateApp(Today);
        var keepEveryday = await PopulateAsync(app.Api, app.Services);
        var doomed = await BudgetKit.CreateBudgetAsync(app.Api.Client, "Doomed");
        await PopulateAsync(app.Api.ForBudget(doomed), app.Services);

        var adminId = await BudgetKit.AddUserAsync(app.Services, "deleting.admin", isAdmin: true, password: BudgetKit.Password);
        var memberId = await BudgetKit.AddUserAsync(app.Services, "deleting.member", password: BudgetKit.Password);
        await BudgetKit.GrantAsync(app.Services, memberId, doomed);
        await app.WithDbAsync(async db =>
        {
            var invite = new Invite { DisplayName = "Pending", TokenHash = new string('A', 64), CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(7), CreatedByUserId = adminId };
            db.Add(invite);
            db.Add(new InviteBudget { InviteId = invite.Id, BudgetId = doomed, CanEdit = true });
            await db.SaveChangesAsync();
        });
        // An import id a merge kept on a category (docs/SPEC.md 4.9, "Merging a category"): only a merge writes one.
        await app.WithDbAsync(async db =>
        {
            db.Add(new CategoryAlias { CategoryId = (await db.Set<Category>().FirstAsync()).Id, ExternalId = "del-alias" });
            // And a need snoozed for a month (4.47).
            db.Add(new NeedSnooze { CategoryId = (await db.Set<Category>().FirstAsync()).Id, Month = Budgeting.Engine.YearMonth.Parse("2026-12").Key });
            await db.SaveChangesAsync();
        }, doomed);
        // A bank connection, a link to the doomed budget's first account and a connect attempt (docs/SPEC.md 4.18): the connect
        // flow needs openfeed, so they are stored directly.
        await app.WithDbAsync(async db =>
        {
            var connection = new Budgeting.Api.BankFeed.BankConnection
            {
                GrantId = "11111111-2222-4333-8444-555555555555", ClientId = "app-00000000-1111-4222-8333-444444444444", DpopThumbprint = "thumb",
                RefreshTokenProtected = "protected", State = Budgeting.Api.BankFeed.BankConnectionState.Working, StateSince = DateTimeOffset.UtcNow,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.Add(connection);
            db.Add(new Budgeting.Api.BankFeed.BankLink
            {
                AccountId = (await db.Set<Account>().FirstAsync()).Id, ConnectionId = connection.Id, BankAccountId = "acct-doomed", BankAccountName = "Invented",
                StartDate = new DateOnly(2026, 11, 1), LinkedAt = DateTimeOffset.UtcNow,
            });
            db.Add(new Budgeting.Api.BankFeed.BankFeedStart { Id = "invented-start-handle", UserId = adminId, ReturnTo = "/b/x", CodeVerifier = "v", Nonce = "n", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }, doomed);
        var before = await FiguresAsync(app.Api, keepEveryday);
        Assert.True(await AnyRowOfAsync(app, doomed));
        await app.WithDbAsync(async db => Assert.True(await db.Set<CategoryAlias>().IgnoreQueryFilters().AnyAsync(a => a.BudgetId == doomed)));
        // The allocation made a row of the moves list, so its removal below is tested, not assumed.
        await app.WithDbAsync(async db =>
            Assert.True(await db.Set<Budgeting.Api.Budget.AllocationChange>().IgnoreQueryFilters().AnyAsync(c => c.BudgetId == doomed)));

        var admin = app.ClientAs(adminId);
        await TestApi.Problem(await DeleteBudget(admin, doomed, "doomed", BudgetKit.Password), HttpStatusCode.BadRequest);
        await TestApi.Problem(await DeleteBudget(admin, doomed, "Doomed", null), HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteBudget(app.ClientAs(memberId), doomed, "Doomed", BudgetKit.Password)).StatusCode);
        Assert.True(await AnyRowOfAsync(app, doomed));

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteBudget(admin, doomed, "Doomed", BudgetKit.Password)).StatusCode);

        Assert.False(await AnyRowOfAsync(app, doomed));
        await app.WithDbAsync(async db =>
        {
            Assert.False(await db.Set<Budgeting.Api.Budgets.Budget>().AnyAsync(b => b.Id == doomed));
            Assert.False(await db.Set<BudgetAccess>().AnyAsync(a => a.BudgetId == doomed));
            Assert.False(await db.Set<InviteBudget>().AnyAsync(a => a.BudgetId == doomed));
            Assert.True(await db.Set<Invite>().AnyAsync(i => i.DisplayName == "Pending")); // the invite itself stays
        });
        Assert.Equal(before, await FiguresAsync(app.Api, keepEveryday));
        Assert.Equal([TestHost.DefaultBudgetId], (await BudgetKit.BudgetsAsync(admin)).Select(b => b.Id));
    }

    [Fact]
    public async Task A_deletion_that_fails_part_way_removes_nothing_and_asks_to_try_again()
    {
        using var app = new FixedDateApp(Today);
        var doomed = await BudgetKit.CreateBudgetAsync(app.Api.Client, "Stuck");
        var doomedApi = app.Api.ForBudget(doomed);
        var everyday = await PopulateAsync(doomedApi, app.Services);
        var before = await FiguresAsync(doomedApi, everyday);
        // A row in another budget that still points at this budget's account, as a write racing the deletion could leave.
        await app.WithDbAsync(async db =>
        {
            db.Add(new Transaction { AccountId = everyday, Date = new DateOnly(2026, 11, 7), AmountCents = -1, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });
        var adminId = await BudgetKit.AddUserAsync(app.Services, "stuck.admin", isAdmin: true, password: BudgetKit.Password);

        await TestApi.Problem(await DeleteBudget(app.ClientAs(adminId), doomed, "Stuck", BudgetKit.Password), HttpStatusCode.Conflict);

        Assert.Equal(before, await FiguresAsync(doomedApi, everyday));
        Assert.Contains(await BudgetKit.BudgetsAsync(app.Api.Client), b => b.Id == doomed);
    }
}
