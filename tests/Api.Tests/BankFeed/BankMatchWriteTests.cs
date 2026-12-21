using System.Net;
using System.Text.Json;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// Approving a proposed match, Merge and Unmatch by hand, and their undo (docs/SPEC.md 4.19), against
/// <see cref="StubOpenfeed"/>. All values are synthetic.
/// </summary>
public class BankMatchWriteTests
{
    private const string Bank = "acct-match-2";

    /// <summary>A linked account whose typed row the pull matched: the typed row's id.</summary>
    private static async Task<(Guid Account, Guid Connection, Guid Typed)> MatchedAsync(BankFeedApp app, TestApi api, string merchant = "Invented Grocer")
    {
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50", merchant, "GROCER MEMO"));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-10", -4250, payee: "My Grocer", memo: "weekly shop");
        await PullKit.PullAsync(app, connection);
        Assert.NotNull(await MatchKit.MatchOfAsync(app, typed));
        return (account, connection, typed);
    }

    private static Task<HttpResponseMessage> Merge(TestApi api, Guid bankId, Guid typedId) =>
        api.Post("/api/transactions/merge", new { bankId, typedId });

    private static Task<HttpResponseMessage> Unmatch(TestApi api, Guid id) => api.Post($"/api/transactions/{id}/unmatch", null);

    private static async Task<string> Refused(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(code, body.GetProperty("code").GetString());
        return body.GetProperty("detail").GetString()!;
    }

    [Theory]
    [InlineData("save")]
    [InlineData("tick")]
    [InlineData("bulk")]
    public async Task Approving_a_proposed_match_by_any_path_accepts_it(string path)
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, _, typed) = await MatchedAsync(app, api);
        Assert.True((await MatchKit.RegisterRowAsync(api, account, typed)).GetProperty("proposedMatch").GetBoolean());

        if (path == "save") await api.Ok(api.Patch($"/api/transactions/{typed}", new { approveIfReady = true }));
        else if (path == "tick") await api.Ok(api.Patch($"/api/transactions/{typed}", new { cleared = true }));
        else await api.Ok(api.Post("/api/transactions/bulk", new { action = "clear", ids = new[] { typed } }));

        var view = await MatchKit.RegisterRowAsync(api, account, typed);
        Assert.False(view.GetProperty("proposedMatch").GetBoolean());
        Assert.False(view.GetProperty("needsApproval").GetBoolean());
        Assert.NotNull(await MatchKit.MatchOfAsync(app, typed));
        // An accepted match cannot be unmatched.
        await Refused(await Unmatch(api, typed), HttpStatusCode.Conflict, "unmatch_not_possible");
    }

    [Fact]
    public async Task Unmatch_puts_the_typed_row_back_and_adds_the_bank_row_waiting_with_a_provisional_payee()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, typed) = await MatchedAsync(app, api, merchant: "Invented Bank Grocer");

        var answer = await api.Ok(Unmatch(api, typed));

        Assert.NotEqual(JsonValueKind.Null, answer.GetProperty("undoStepId").ValueKind);
        Assert.False(answer.GetProperty("proposedMatch").GetBoolean());
        var row = (await MatchKit.RowAsync(app, typed))!;
        Assert.Equal(((string?)null, new DateOnly(2026, 11, 10), TransactionState.Cleared, false), (row.ImportId, row.Date, row.State, row.NeedsApproval));
        Assert.Null(await MatchKit.MatchOfAsync(app, typed));
        var bank = Assert.Single(await PullKit.RowsAsync(app, account));
        Assert.Equal((MatchKit.ImportIdOf(Bank, "tx-1"), new DateOnly(2026, 11, 12), -4250L, "GROCER MEMO", TransactionState.Uncleared, true),
            (bank.ImportId, bank.Date, bank.AmountCents, bank.Memo, bank.State, bank.NeedsApproval));
        Payee? payee = null;
        await app.Db(async db => payee = await db.Set<Payee>().IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == bank.PayeeId));
        Assert.Equal(("Invented Bank Grocer", true), (payee!.Name, payee.IsProvisional));

        // A pull after it brings nothing new and matches nothing.
        var again = await PullKit.PullAsync(app, connection);
        var counts = Assert.Single(again.Links).Value;
        Assert.Equal((0, 1, 0), (counts.Created, counts.AlreadyIn, counts.Matched));
        Assert.Single(await PullKit.RowsAsync(app, account));
    }

    [Fact]
    public async Task Unmatch_gives_the_bank_row_the_payee_a_payee_rule_names()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, _, typed) = await MatchedAsync(app, api, merchant: "Invented Ruled Grocer");
        var target = await MatchKit.TypedAsync(api, await PullKit.AccountAsync(app), "2026-11-01", -100, payee: "Rule Target Grocer");
        var targetPayee = (await MatchKit.RowAsync(app, target))!.PayeeId!.Value;
        await app.DbIn(async db =>
        {
            db.Add(new PayeeRule
            {
                Kind = PayeeRuleKind.Contains, Text = "Ruled", NormalisedText = Payee.Normalise("Ruled"),
                PayeeId = targetPayee, CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }, null);

        await api.Ok(Unmatch(api, typed));

        Assert.Equal(targetPayee, Assert.Single(await PullKit.RowsAsync(app, account)).PayeeId);
    }

    [Fact]
    public async Task Unmatch_on_a_row_that_is_not_a_proposed_match_is_refused()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-10", -4250);

        var detail = await Refused(await Unmatch(api, typed), HttpStatusCode.Conflict, "unmatch_not_possible");

        Assert.Equal("Only a matched row still waiting for approval can be unmatched.", detail);
        Assert.Equal(HttpStatusCode.NotFound, (await Unmatch(api, Guid.NewGuid())).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Merge_makes_the_typed_row_the_match_whichever_came_first_and_however_far_apart(bool bankFirst)
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        Guid typed;
        if (bankFirst)
        {
            await PullKit.PullAsync(app, connection);
            typed = await MatchKit.TypedAsync(api, account, "2026-11-30", -4250);
        }
        else
        {
            // Typed long before: outside the window, so the pull adds the bank row.
            typed = await MatchKit.TypedAsync(api, account, "2026-11-02", -4250);
            await PullKit.PullAsync(app, connection);
        }
        var bank = Assert.Single(await PullKit.RowsAsync(app, account));

        var answer = await api.Ok(Merge(api, bank.Id, typed));

        Assert.Equal(typed, answer.Id());
        Assert.True(answer.GetProperty("proposedMatch").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, answer.GetProperty("undoStepId").ValueKind);
        Assert.Null(await MatchKit.RowAsync(app, bank.Id));
        Assert.Equal(0, await MatchKit.TombstonesAsync(app, account));
        var row = (await MatchKit.RowAsync(app, typed))!;
        Assert.Equal((MatchKit.ImportIdOf(Bank, "tx-1"), new DateOnly(2026, 11, 12), TransactionState.Uncleared, true),
            (row.ImportId, row.Date, row.State, row.NeedsApproval));
        var match = (await MatchKit.MatchOfAsync(app, typed))!;
        Assert.Equal((bankFirst ? new DateOnly(2026, 11, 30) : new DateOnly(2026, 11, 2), TransactionState.Cleared, "Invented Grocer"),
            (match.TypedDate, match.TypedState, match.BankPayeeName));
        // A pull after it counts the bank row as already in.
        var again = Assert.Single((await PullKit.PullAsync(app, connection)).Links).Value;
        Assert.Equal((0, 1), (again.Created, again.AlreadyIn));
    }

    [Fact]
    public async Task Merge_refuses_naming_the_first_rule_broken()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank,
            MatchKit.Bank("tx-1", "2026-11-12", "-42.50"), MatchKit.Bank("tx-2", "2026-11-20", "-9.99"), MatchKit.Bank("tx-3", "2026-11-25", "-15.00"));
        var proposedTyped = await MatchKit.TypedAsync(api, account, "2026-11-25", -1500);
        await PullKit.PullAsync(app, connection);
        var fed = await PullKit.RowsAsync(app, account);
        var bank = fed.Single(t => t.AmountCents == -4250);
        var approvedBank = fed.Single(t => t.AmountCents == -999);
        await api.Ok(api.Patch($"/api/transactions/{approvedBank.Id}", new { categoryId = await api.Spending(), cleared = true }));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-12", -4250);
        var other = await PullKit.AccountAsync(app);
        var elsewhere = await MatchKit.TypedAsync(api, other, "2026-11-12", -4250);
        var wrongAmount = await MatchKit.TypedAsync(api, account, "2026-11-12", -4251);
        var reconciled = await MatchKit.TypedAsync(api, account, "2026-11-12", -4250);
        await MatchKit.SetAsync(app, reconciled, t => t.State = TransactionState.Reconciled);
        var starting = (await MatchKit.AllOnAsync(app, account)).Single(t => t.IsStartingBalance).Id;
        var balancing = await MatchKit.TypedAsync(api, account, "2026-11-12", -4250);
        await MatchKit.SetAsync(app, balancing, t => t.IsBalancing = true);

        var cases = new (Guid Bank, Guid Typed, string Words)[]
        {
            (typed, typed, BankMatchWriter.NotBankText),
            (approvedBank.Id, typed, BankMatchWriter.BankApprovedText),
            (proposedTyped, typed, BankMatchWriter.BankIsMatchText),
            (bank.Id, approvedBank.Id, BankMatchWriter.TypedImportedText),
            (bank.Id, starting, BankMatchWriter.TypedSystemText),
            (bank.Id, balancing, BankMatchWriter.TypedSystemText),
            (bank.Id, reconciled, BankMatchWriter.TypedReconciledText),
            (bank.Id, elsewhere, BankMatchWriter.AccountsText),
            (bank.Id, wrongAmount, BankMatchWriter.AmountsText),
        };
        foreach (var (bankId, typedId, words) in cases)
            Assert.Equal(words, await Refused(await Merge(api, bankId, typedId), HttpStatusCode.BadRequest, "merge_not_possible"));
        // Nothing changed.
        Assert.NotNull(await MatchKit.RowAsync(app, bank.Id));
        Assert.Null((await MatchKit.RowAsync(app, typed))!.ImportId);
        Assert.Equal(HttpStatusCode.NotFound, (await Merge(api, Guid.NewGuid(), typed)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Merge(api, bank.Id, Guid.NewGuid())).StatusCode);
    }

    [Fact]
    public async Task Merge_refuses_a_line_of_a_split()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        await PullKit.PullAsync(app, connection);
        var bank = Assert.Single(await PullKit.RowsAsync(app, account));
        var split = (await api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-28", amountCents = -8500, payeeName = "Split Shop", cleared = true,
            splits = new object[] { new { categoryId = await api.Spending(), amountCents = -4250 }, new { categoryId = await api.Spending(), amountCents = -4250 } },
        })).Id();
        var line = (await MatchKit.AllOnAsync(app, account)).First(t => t.SplitParentId == split).Id;

        Assert.Equal(BankMatchWriter.SplitLineText, await Refused(await Merge(api, bank.Id, line), HttpStatusCode.BadRequest, "merge_not_possible"));
    }

    [Fact]
    public async Task Undo_and_redo_of_a_merge_put_both_rows_back_and_merge_them_again()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        await PullKit.PullAsync(app, connection);
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-30", -4250);
        var bank = Assert.Single(await PullKit.RowsAsync(app, account));
        var typedBefore = (await MatchKit.RowAsync(app, typed))!;
        var step = (await api.Ok(Merge(api, bank.Id, typed))).GetProperty("undoStepId").GetGuid();

        await api.Ok(api.Post($"/api/undo-steps/{step}/undo", null));

        var back = (await MatchKit.RowAsync(app, bank.Id))!;
        Assert.Equal((bank.ImportId, bank.Date, bank.AmountCents, bank.PayeeId, bank.NeedsApproval), (back.ImportId, back.Date, back.AmountCents, back.PayeeId, back.NeedsApproval));
        var typedBack = (await MatchKit.RowAsync(app, typed))!;
        Assert.Equal((typedBefore.ImportId, typedBefore.Date, typedBefore.State, typedBefore.NeedsApproval),
            (typedBack.ImportId, typedBack.Date, typedBack.State, typedBack.NeedsApproval));
        Assert.Null(await MatchKit.MatchOfAsync(app, typed));
        Assert.Equal(0, await MatchKit.TombstonesAsync(app, account));

        await api.Ok(api.Post($"/api/undo-steps/{step}/redo", null));

        Assert.Null(await MatchKit.RowAsync(app, bank.Id));
        Assert.Equal(bank.ImportId, (await MatchKit.RowAsync(app, typed))!.ImportId);
        Assert.NotNull(await MatchKit.MatchOfAsync(app, typed));
    }

    [Fact]
    public async Task Undo_and_redo_of_an_unmatch_put_the_match_back_and_unmatch_it_again()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, _, typed) = await MatchedAsync(app, api);
        var matchBefore = (await MatchKit.MatchOfAsync(app, typed))!;
        var step = (await api.Ok(Unmatch(api, typed))).GetProperty("undoStepId").GetGuid();
        var added = Assert.Single(await PullKit.RowsAsync(app, account));

        await api.Ok(api.Post($"/api/undo-steps/{step}/undo", null));

        Assert.Null(await MatchKit.RowAsync(app, added.Id));
        var row = (await MatchKit.RowAsync(app, typed))!;
        Assert.Equal((MatchKit.ImportIdOf(Bank, "tx-1"), new DateOnly(2026, 11, 12), TransactionState.Uncleared, true), (row.ImportId, row.Date, row.State, row.NeedsApproval));
        var match = (await MatchKit.MatchOfAsync(app, typed))!;
        Assert.Equal((matchBefore.Id, matchBefore.TypedDate, matchBefore.BankPayeeName, matchBefore.BankMemo), (match.Id, match.TypedDate, match.BankPayeeName, match.BankMemo));
        Assert.Equal(0, await MatchKit.TombstonesAsync(app, account));
        Assert.True((await MatchKit.RegisterRowAsync(api, account, typed)).GetProperty("proposedMatch").GetBoolean());

        await api.Ok(api.Post($"/api/undo-steps/{step}/redo", null));

        Assert.Null(await MatchKit.MatchOfAsync(app, typed));
        Assert.Equal(added.Id, Assert.Single(await PullKit.RowsAsync(app, account)).Id);
    }

    [Fact]
    public async Task Undo_of_deleting_a_matched_row_puts_its_match_back()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, _, typed) = await MatchedAsync(app, api);
        var step = (await api.Ok(api.Delete($"/api/transactions/{typed}"))).GetProperty("undoStepId").GetGuid();
        Assert.Null(await MatchKit.MatchOfAsync(app, typed));

        await api.Ok(api.Post($"/api/undo-steps/{step}/undo", null));

        Assert.NotNull(await MatchKit.MatchOfAsync(app, typed));
        Assert.True((await MatchKit.RegisterRowAsync(api, account, typed)).GetProperty("proposedMatch").GetBoolean());
    }

    [Fact]
    public async Task Http_ingest_refuses_an_import_id_kept_for_the_bank_feed_and_imports_nothing()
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
                new { importId = "bank-feed:forged", date = "2026-11-12", amountCents = -4250 },
            },
        });

        Assert.Equal("Transaction 2: import IDs starting bank-feed: are kept for the bank feed. Nothing was imported.",
            await TestApi.Problem(response, HttpStatusCode.BadRequest));
        Assert.DoesNotContain(await MatchKit.AllOnAsync(app, account), t => t.ImportId is not null);
    }

    [Fact]
    public async Task Register_rows_name_their_part_in_a_merge()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        await PullKit.PullAsync(app, connection);
        var bank = Assert.Single(await PullKit.RowsAsync(app, account));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-30", -4250);
        var starting = (await MatchKit.AllOnAsync(app, account)).Single(t => t.IsStartingBalance).Id;

        Assert.Equal("bank", (await MatchKit.RegisterRowAsync(api, account, bank.Id)).GetProperty("matchRole").GetString());
        Assert.Equal("typed", (await MatchKit.RegisterRowAsync(api, account, typed)).GetProperty("matchRole").GetString());
        Assert.Equal(JsonValueKind.Null, (await MatchKit.RegisterRowAsync(api, account, starting)).GetProperty("matchRole").ValueKind);
        var all = (await api.Get("/api/transactions")).GetProperty("transactions").EnumerateArray().Single(r => r.Id() == bank.Id);
        Assert.Equal("bank", all.GetProperty("matchRole").GetString());
        Assert.False(all.GetProperty("proposedMatch").GetBoolean());
    }

    /// <summary>Closes an account in the database, as one closed at zero with a bank row still waiting would be.</summary>
    private static Task CloseInDbAsync(BankFeedApp app, Guid account) => app.DbIn(async db =>
    {
        (await db.Set<Budgeting.Api.Accounts.Account>().SingleAsync(a => a.Id == account)).IsClosed = true;
        await db.SaveChangesAsync();
    });

    [Fact]
    public async Task Merge_on_a_closed_account_is_refused_and_both_rows_stay()
    {
        // Security review, 21 December 2026: Merge removes a row, so it would change a closed account's balance.
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        await PullKit.PullAsync(app, connection);
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-30", -4250);
        var bank = Assert.Single(await PullKit.RowsAsync(app, account));
        await CloseInDbAsync(app, account);

        Assert.EndsWith("is closed. Reopen it first.", await Refused(await Merge(api, bank.Id, typed), HttpStatusCode.Conflict, "account_closed"));

        Assert.NotNull(await MatchKit.RowAsync(app, bank.Id));
        Assert.Null(await MatchKit.MatchOfAsync(app, typed));
    }

    [Fact]
    public async Task Unmatch_on_a_closed_account_is_refused_and_the_match_stays()
    {
        // Unmatch adds the bank row back, so it would change a closed account's balance. The bank row's way back in (the fed
        // path) refuses a closed account first, in its own words; the journal's rule stands behind it.
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, _, typed) = await MatchedAsync(app, api);
        await CloseInDbAsync(app, account);

        Assert.Contains("is closed. Reopen it", await TestApi.Problem(await Unmatch(api, typed), HttpStatusCode.Conflict));

        Assert.NotNull(await MatchKit.MatchOfAsync(app, typed));
        Assert.Single(await MatchKit.AllOnAsync(app, account), t => t.Id == typed);
    }
}
