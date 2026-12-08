using System.Text.Json.Nodes;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.BankFeed;
using Budgeting.Api.Tests.Import;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Payees;

/// <summary>
/// Payee rules where rows arrive (docs/SPEC.md 4.12, "Payee rules"): a bank feed row's payee is decided by a matching rule and
/// no provisional payee is made; HTTP ingest and the YNAB importer never read a rule. Rules are stored straight into the
/// database here; the Payees window's endpoints are tested in <c>PayeeRuleWindowTests</c>. All names and figures are invented.
/// </summary>
public class PayeeRuleArrivalTests
{
    private const string Bank = "acct-rules-1";

    private static JsonObject Fed(string id, string merchant, string posted = "2026-11-02T01:00:00Z")
    {
        var t = StubOpenfeed.Transaction(id, amount: "-12.34");
        t["postedDateTime"] = posted;
        t["merchantName"] = merchant;
        return t;
    }

    private sealed record Fixture(BankFeedApp App, TestApi Api, Guid Account, Guid Connection);

    private static async Task<Fixture> StartAsync(BankFeedApp app)
    {
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        return new Fixture(app, api, account, connection);
    }

    private static async Task PullAsync(Fixture f, params JsonObject[] rows)
    {
        f.App.Openfeed.TransactionPages.Clear();
        f.App.Openfeed.TransactionPages.Add([.. rows]);
        await PullKit.PullAsync(f.App, f.Connection);
    }

    /// <summary>A payee typed by hand (so confirmed), with <paramref name="categoryId"/> as its last category.</summary>
    private static async Task<Guid> HandPayeeAsync(Fixture f, string name, Guid categoryId)
    {
        await f.Api.CreateTransaction(new { accountId = f.Account, date = "2026-10-01", amountCents = -100, payeeName = name, categoryId, cleared = true });
        return (await f.Api.Get("/api/payees?query=" + Uri.EscapeDataString(name))).EnumerateArray().Single().Id();
    }

    internal static PayeeRule Rule(PayeeRuleKind kind, string text, Guid payeeId) => new()
    {
        Kind = kind, Text = text, NormalisedText = Payee.Normalise(text), PayeeId = payeeId, CreatedAt = Budgeting.Api.Data.Timestamps.ToMicroseconds(DateTimeOffset.UtcNow),
    };

    private static async Task AddRulesAsync(BankFeedApp app, params PayeeRule[] rules) => await app.DbIn(async db =>
    {
        db.AddRange(rules);
        await db.SaveChangesAsync();
    });

    private static async Task<List<Payee>> PayeesAsync(BankFeedApp app)
    {
        List<Payee> found = [];
        await app.DbIn(async db => found = await db.Set<Payee>().AsNoTracking().ToListAsync());
        return found;
    }

    private static async Task<Transaction> FedRowAsync(Fixture f, string importId) =>
        Assert.Single(await PullKit.RowsAsync(f.App, f.Account), r => r.ImportId == FeedRowsImportId(importId));

    private static string FeedRowsImportId(string id) => Budgeting.Api.BankFeed.FeedRows.ImportIdFor(Bank, id);

    [Fact]
    public async Task A_fed_row_whose_whole_name_an_equals_rule_names_lands_on_the_rules_payee_with_its_category_and_makes_no_payee()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var category = await f.Api.Spending();
        var mart = await HandPayeeAsync(f, "Invented Mart", category);
        await AddRulesAsync(app, Rule(PayeeRuleKind.Equals, "INVENTED MART 5434 NOWHERE", mart));
        var payeesBefore = (await PayeesAsync(app)).Count;

        await PullAsync(f, Fed("tx-1", "invented mart   5434 nowhere"));

        var row = await FedRowAsync(f, "tx-1");
        Assert.Equal((mart, category, true), (row.PayeeId, row.CategoryId, row.NeedsApproval));
        Assert.Equal(payeesBefore, (await PayeesAsync(app)).Count);
        Assert.DoesNotContain(await PayeesAsync(app), p => p.IsProvisional);
    }

    [Fact]
    public async Task A_fed_row_whose_name_holds_a_contains_rules_text_lands_on_the_rules_payee_and_makes_no_provisional_payee()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var mart = await HandPayeeAsync(f, "Invented Mart", await f.Api.Spending());
        await AddRulesAsync(app, Rule(PayeeRuleKind.Contains, "Invented Mart", mart));

        await PullAsync(f, Fed("tx-1", "INVENTED MART 5434 NOWHERE"), Fed("tx-2", "INVENTED MART 0071 ELSEWHERE"));

        Assert.Equal(mart, (await FedRowAsync(f, "tx-1")).PayeeId);
        Assert.Equal(mart, (await FedRowAsync(f, "tx-2")).PayeeId);
        Assert.DoesNotContain(await PayeesAsync(app), p => p.IsProvisional);
        Assert.DoesNotContain(await PayeesAsync(app), p => p.Name.Contains("5434", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_matching_rule_decides_the_payee_over_a_payee_that_answers_to_the_name()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var mart = await HandPayeeAsync(f, "Invented Mart", await f.Api.Spending());
        await PullAsync(f, Fed("tx-1", "INVENTED MART 5434 NOWHERE"));
        var raw = (await FedRowAsync(f, "tx-1")).PayeeId;
        Assert.NotEqual(mart, raw);
        await AddRulesAsync(app, Rule(PayeeRuleKind.Contains, "INVENTED MART", mart));

        await PullAsync(f, Fed("tx-2", "INVENTED MART 5434 NOWHERE", posted: "2026-11-03T01:00:00Z"));

        Assert.Equal(mart, (await FedRowAsync(f, "tx-2")).PayeeId);
        // The earlier row is approved-or-not as it was: a pull moves no stored row.
        Assert.Equal(raw, (await FedRowAsync(f, "tx-1")).PayeeId);
    }

    [Fact]
    public async Task A_fed_row_no_rule_matches_still_makes_a_provisional_payee()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var mart = await HandPayeeAsync(f, "Invented Mart", await f.Api.Spending());
        await AddRulesAsync(app, Rule(PayeeRuleKind.Contains, "INVENTED MART", mart), Rule(PayeeRuleKind.Equals, "INVENTED BAKERY", mart));

        await PullAsync(f, Fed("tx-1", "INVENTED BAKERY 0042"));

        var row = await FedRowAsync(f, "tx-1");
        var payee = Assert.Single(await PayeesAsync(app), p => p.Id == row.PayeeId);
        Assert.Equal(("INVENTED BAKERY 0042", true), (payee.Name, payee.IsProvisional));
    }

    [Fact]
    public async Task HTTP_ingest_never_reads_a_rule()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var mart = await HandPayeeAsync(f, "Invented Mart", await f.Api.Spending());
        await AddRulesAsync(app, Rule(PayeeRuleKind.Contains, "INVENTED MART", mart), Rule(PayeeRuleKind.Equals, "INVENTED MART 0099", mart));

        var id = (await f.Api.Ingest(f.Account, new { importId = "http:1", date = "2026-11-06", amountCents = -1500, payeeName = "INVENTED MART 0099" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();

        Transaction? row = null;
        await app.DbIn(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id));
        Assert.NotNull(row);
        Assert.NotEqual(mart, row.PayeeId);
        Assert.Equal("INVENTED MART 0099", Assert.Single(await PayeesAsync(app), p => p.Id == row.PayeeId).Name);
    }

    [Fact]
    public async Task The_YNAB_importer_never_reads_a_rule()
    {
        using var app = new ImportApp();
        var other = new Payee { Name = "Invented Rule Target" };
        await app.WithDbAsync(async db =>
        {
            db.Add(other);
            db.Add(new PayeeName { PayeeId = other.Id, Name = other.Name, NormalisedName = Payee.Normalise(other.Name) });
            db.Add(Rule(PayeeRuleKind.Contains, "BAKERY", other.Id));
            db.Add(Rule(PayeeRuleKind.Equals, "BAKERY", other.Id));
            await db.SaveChangesAsync();
        });
        app.X = ExportBuilder.Household();

        await app.ImportOk();

        var onRulePayee = -1;
        var onBakery = 0;
        await app.WithDbAsync(async db =>
        {
            onRulePayee = await db.Set<Transaction>().CountAsync(t => t.PayeeId == other.Id);
            onBakery = await db.Set<Transaction>().Join(db.Set<Payee>(), t => t.PayeeId, p => p.Id, (t, p) => p.Name).CountAsync(n => n == "Bakery");
        });
        Assert.Equal(0, onRulePayee);
        Assert.True(onBakery > 0, "The import landed no row on Bakery.");
    }
}
