using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.BankFeed;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Payees;

/// <summary>
/// Provisional payees (docs/SPEC.md 4.12): a payee a bank feed row makes stays out of the payee lists and Delete unused
/// until a row naming it is approved or a person or HTTP ingest names it. Rows arrive through a real pull against
/// <see cref="StubOpenfeed"/>. All names and figures are invented.
/// </summary>
public class ProvisionalPayeeTests
{
    private const string Bank = "acct-provisional-1";
    private const string Raw = "INVENTED MART 5434 NOWHERE";

    private static JsonObject Fed(string id, string merchant = Raw, string amount = "-12.34", string posted = "2026-11-02T01:00:00Z")
    {
        var t = StubOpenfeed.Transaction(id, amount: amount);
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

    private static async Task<Payee?> PayeeNamedAsync(BankFeedApp app, string name)
    {
        Payee? found = null;
        await app.DbIn(async db => found = await db.Set<Payee>().AsNoTracking().SingleOrDefaultAsync(p => p.Name == name));
        return found;
    }

    private static async Task<Payee> PayeeAsync(BankFeedApp app, Guid id)
    {
        Payee? found = null;
        await app.DbIn(async db => found = await db.Set<Payee>().AsNoTracking().SingleAsync(p => p.Id == id));
        return found!;
    }

    private static async Task<List<string>> SearchedAsync(TestApi api, string query) =>
        (await api.Get("/api/payees?query=" + Uri.EscapeDataString(query))).EnumerateArray().Select(p => p.Str("name")!).ToList();

    private static async Task<List<string>> AllNamesAsync(TestApi api) =>
        (await api.Get("/api/payees/all")).EnumerateArray().Select(p => p.Str("name")!).ToList();

    private static async Task<Guid> OnlyFedRowAsync(Fixture f) => Assert.Single(await PullKit.RowsAsync(f.App, f.Account)).Id;

    private static async Task<Guid> FedPayeeIdAsync(Fixture f) => Assert.Single(await PullKit.RowsAsync(f.App, f.Account)).PayeeId!.Value;

    /// <summary>The one payee every fed row on the account names.</summary>
    private static async Task<Guid> FedPayeeIdAsync2(Fixture f) =>
        Assert.Single((await PullKit.RowsAsync(f.App, f.Account)).Select(r => r.PayeeId!.Value).Distinct());

    // ---------------------------------------------------------------- set by the feed, hidden from the lists

    [Fact]
    public async Task A_fed_row_makes_a_provisional_payee_that_the_register_names_but_neither_payee_list_offers()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);

        await PullAsync(f, Fed("tx-1"));

        var payee = await PayeeNamedAsync(app, Raw);
        Assert.NotNull(payee);
        Assert.True(payee.IsProvisional);
        Assert.Equal(0, payee.Revision);
        var row = (await f.Api.Transactions(f.Account)).EnumerateArray().Single(t => t.Str("payeeName") == Raw);
        Assert.Equal(payee.Id, row.GetProperty("payeeId").GetGuid());
        Assert.DoesNotContain(Raw, await SearchedAsync(f.Api, "INVENTED MART"));
        Assert.DoesNotContain(Raw, await SearchedAsync(f.Api, ""));
        Assert.DoesNotContain(Raw, await AllNamesAsync(f.Api));
    }

    [Fact]
    public async Task Renaming_a_waiting_rows_payee_leaves_the_raw_payee_out_of_the_lists_and_out_of_Delete_unused()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1"));
        var row = await OnlyFedRowAsync(f);
        var raw = await FedPayeeIdAsync(f);

        await f.Api.Ok(f.Api.Patch($"/api/transactions/{row}", new { payeeName = "Invented Mart" }));

        Assert.True((await PayeeAsync(app, raw)).IsProvisional);
        var all = await AllNamesAsync(f.Api);
        Assert.Contains("Invented Mart", all);
        Assert.DoesNotContain(Raw, all);
        Assert.DoesNotContain(Raw, await SearchedAsync(f.Api, "INVENTED"));
        // The raw payee now names no row: an ordinary payee would be unused, but a provisional one is neither counted nor deleted.
        var refused = await f.Api.Post("/api/payees/delete-unused", new { expectedCount = 1 });
        await TestApi.Problem(refused, System.Net.HttpStatusCode.Conflict);
        var deleted = await f.Api.Ok(f.Api.Post("/api/payees/delete-unused", new { expectedCount = 0 }));
        Assert.Equal(0, deleted.GetProperty("deletedCount").GetInt32());
        Assert.NotNull(await PayeeNamedAsync(app, Raw));
    }

    [Fact]
    public async Task A_fed_row_naming_an_existing_payee_leaves_it_as_it_is()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var category = await f.Api.Spending();
        await f.Api.CreateTransaction(new { accountId = f.Account, date = "2026-11-01", amountCents = -100, payeeName = "Invented Grocer", categoryId = category });
        await PullAsync(f, Fed("tx-1"));

        await PullAsync(f, Fed("tx-2", "Invented Grocer", posted: "2026-11-03T01:00:00Z"), Fed("tx-3", Raw, posted: "2026-11-03T01:00:00Z"));

        Assert.False((await PayeeNamedAsync(app, "Invented Grocer"))!.IsProvisional);
        // A second fed row naming the provisional payee leaves it provisional: only approval or a person confirms it.
        Assert.True((await PayeeNamedAsync(app, Raw))!.IsProvisional);
        Assert.Contains("Invented Grocer", await AllNamesAsync(f.Api));
    }

    // ---------------------------------------------------------------- cleared by approval

    [Fact]
    public async Task Save_with_approveIfReady_that_approves_the_row_confirms_its_payee_without_raising_its_revision()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1"));
        var row = await OnlyFedRowAsync(f);
        var payee = await FedPayeeIdAsync(f);

        var answer = await f.Api.Ok(f.Api.Patch($"/api/transactions/{row}", new { categoryId = await f.Api.Spending(), approveIfReady = true }));

        Assert.True(answer.GetProperty("approvedNow").GetBoolean());
        var stored = await PayeeAsync(app, payee);
        Assert.False(stored.IsProvisional);
        Assert.Equal(0, stored.Revision);
        Assert.Contains(Raw, await AllNamesAsync(f.Api));
        Assert.Contains(Raw, await SearchedAsync(f.Api, "INVENTED MART"));
    }

    [Fact]
    public async Task An_edit_that_neither_approves_nor_names_the_payee_leaves_it_provisional()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1"));
        var row = await OnlyFedRowAsync(f);
        var payee = await FedPayeeIdAsync(f);

        // Save on a row that may not be cleared yet (no category) stays waiting; a category alone approves nothing.
        var answer = await f.Api.Ok(f.Api.Patch($"/api/transactions/{row}", new { memo = "edited", approveIfReady = true }));
        Assert.False(answer.GetProperty("approvedNow").GetBoolean());
        await f.Api.Ok(f.Api.Patch($"/api/transactions/{row}", new { categoryId = await f.Api.Spending() }));

        Assert.True((await PayeeAsync(app, payee)).IsProvisional);
    }

    [Fact]
    public async Task A_tick_that_approves_the_row_confirms_its_payee()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1"));
        var row = await OnlyFedRowAsync(f);
        var payee = await FedPayeeIdAsync(f);
        await f.Api.Ok(f.Api.Patch($"/api/transactions/{row}", new { categoryId = await f.Api.Spending() }));

        await f.Api.Ok(f.Api.Patch($"/api/transactions/{row}", new { cleared = true }));

        var stored = await PayeeAsync(app, payee);
        Assert.False(stored.IsProvisional);
        Assert.Equal(0, stored.Revision);
    }

    [Fact]
    public async Task A_bulk_clear_that_approves_rows_confirms_their_payees_and_leaves_a_skipped_rows_payee_provisional()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1"), Fed("tx-2", "INVENTED CAFE 0002", "-5.00"));
        var rows = await PullKit.RowsAsync(app, f.Account);
        var approved = rows.Single(r => r.AmountCents == -1234);
        var skipped = rows.Single(r => r.AmountCents == -500);
        await f.Api.Ok(f.Api.Patch($"/api/transactions/{approved.Id}", new { categoryId = await f.Api.Spending() }));

        var result = await f.Api.Ok(f.Api.Post("/api/transactions/bulk", new { ids = new[] { approved.Id, skipped.Id }, action = "clear" }));

        Assert.Equal(1, result.GetProperty("skippedNoCategory").GetInt32());
        var confirmed = await PayeeAsync(app, approved.PayeeId!.Value);
        Assert.False(confirmed.IsProvisional);
        Assert.Equal(0, confirmed.Revision);
        Assert.True((await PayeeAsync(app, skipped.PayeeId!.Value)).IsProvisional);
    }

    [Fact]
    public async Task Approving_after_renaming_confirms_the_new_payee_and_leaves_the_raw_one_provisional()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1"));
        var row = await OnlyFedRowAsync(f);
        var raw = await FedPayeeIdAsync(f);

        await f.Api.Ok(f.Api.Patch($"/api/transactions/{row}", new { payeeName = "Invented Mart", categoryId = await f.Api.Spending(), approveIfReady = true }));

        Assert.True((await PayeeAsync(app, raw)).IsProvisional);
        Assert.False((await PayeeNamedAsync(app, "Invented Mart"))!.IsProvisional);
    }

    // ---------------------------------------------------------------- cleared by a person or HTTP ingest naming it

    [Fact]
    public async Task A_hand_entry_naming_the_payee_by_name_confirms_it_without_raising_its_revision()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1"));
        var payee = await FedPayeeIdAsync(f);

        await f.Api.CreateTransaction(new { accountId = f.Account, date = "2026-11-04", amountCents = -700, payeeName = "invented  mart 5434 nowhere", categoryId = await f.Api.Spending() });

        var stored = await PayeeAsync(app, payee);
        Assert.False(stored.IsProvisional);
        Assert.Equal(0, stored.Revision);
    }

    [Fact]
    public async Task An_edit_naming_the_payee_on_another_row_confirms_it()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1"));
        var payee = await FedPayeeIdAsync(f);
        var other = (await f.Api.CreateTransaction(new { accountId = f.Account, date = "2026-11-04", amountCents = -700, payeeName = "Invented Elsewhere", categoryId = await f.Api.Spending() })).Id();

        await f.Api.Ok(f.Api.Patch($"/api/transactions/{other}", new { payeeName = Raw }));

        Assert.False((await PayeeAsync(app, payee)).IsProvisional);
    }

    [Fact]
    public async Task HTTP_ingest_naming_the_payee_confirms_it_and_the_rows_it_makes_wait_for_approval()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1"));
        var payee = await FedPayeeIdAsync(f);

        await f.Api.Ingest(f.Account, new { importId = "testbank:1", date = "2026-11-05", amountCents = -900, payeeName = Raw });

        Assert.False((await PayeeAsync(app, payee)).IsProvisional);
    }

    // ---------------------------------------------------------------- rename onto a provisional payee's name

    [Fact]
    public async Task Renaming_a_listed_payee_to_a_provisional_payees_name_merges_that_payee_into_it_and_renames_it()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1"), Fed("tx-2", amount: "-5.00"));
        var raw = await FedPayeeIdAsync2(f);
        var category = await f.Api.Spending();
        var typed = (await f.Api.CreateTransaction(new { accountId = f.Account, date = "2026-11-04", amountCents = -700, payeeName = "Invented Mart", categoryId = category })).Id();
        var mart = (await PayeeNamedAsync(app, "Invented Mart"))!.Id;

        var renamed = await f.Api.Ok(f.Api.Patch($"/api/payees/{mart}", new { name = "Invented Mart 5434 Nowhere" }));

        Assert.Equal("Invented Mart 5434 Nowhere", renamed.Str("name"));
        Assert.Contains("Invented Mart", renamed.GetProperty("otherNames").EnumerateArray().Select(n => n.Str("name")));
        Assert.Null(await PayeeNamedAsync(app, Raw));
        var rows = await PullKit.RowsAsync(app, f.Account);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(mart, r.PayeeId);
            Assert.True(r.NeedsApproval);
        });
        var survivor = await PayeeAsync(app, mart);
        Assert.False(survivor.IsProvisional);
        // One write, one rise of the token: the merge raises it and the rename does not again.
        Assert.Equal(1, survivor.Revision);
        var gone = false;
        await app.DbIn(async db => gone = !await db.Set<Payee>().AnyAsync(p => p.Id == raw));
        Assert.True(gone);
        Assert.Contains("Invented Mart 5434 Nowhere", await AllNamesAsync(f.Api));
        Assert.Equal(mart, (await f.Api.Transaction(f.Account, typed)).GetProperty("payeeId").GetGuid());
    }

    [Fact]
    public async Task Renaming_a_payee_to_a_listed_payees_name_is_still_refused()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var category = await f.Api.Spending();
        await f.Api.CreateTransaction(new { accountId = f.Account, date = "2026-11-04", amountCents = -700, payeeName = "Invented Grocer", categoryId = category });
        await f.Api.CreateTransaction(new { accountId = f.Account, date = "2026-11-04", amountCents = -800, payeeName = "Invented Baker", categoryId = category });
        var baker = (await PayeeNamedAsync(app, "Invented Baker"))!.Id;

        var refused = await f.Api.Patch($"/api/payees/{baker}", new { name = "invented grocer" });

        Assert.Contains("Merge this payee into it instead", await TestApi.Problem(refused, System.Net.HttpStatusCode.Conflict), StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- the Payees window naming it by id

    [Fact]
    public async Task Merging_a_payee_into_a_provisional_payee_confirms_it()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1"));
        var raw = await FedPayeeIdAsync(f);
        await f.Api.CreateTransaction(new { accountId = f.Account, date = "2026-11-04", amountCents = -700, payeeName = "Invented Other", categoryId = await f.Api.Spending() });
        var other = (await PayeeNamedAsync(app, "Invented Other"))!.Id;

        await f.Api.Ok(f.Api.Post($"/api/payees/{other}/merge", new { intoId = raw }));

        Assert.False((await PayeeAsync(app, raw)).IsProvisional);
        Assert.Contains(Raw, await AllNamesAsync(f.Api));
    }

    [Fact]
    public async Task A_patch_of_a_provisional_payee_by_id_confirms_it()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1"));
        var raw = await FedPayeeIdAsync(f);

        await f.Api.Ok(f.Api.Patch($"/api/payees/{raw}", new { lastCategoryId = await f.Api.Spending() }));

        Assert.False((await PayeeAsync(app, raw)).IsProvisional);
        Assert.Contains(Raw, await AllNamesAsync(f.Api));
    }

    // ---------------------------------------------------------------- undo

    [Fact]
    public async Task Redoing_an_approval_confirms_the_payee_again_if_it_was_marked_provisional_since()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1"));
        var row = await OnlyFedRowAsync(f);
        var payee = await FedPayeeIdAsync(f);
        var approved = await f.Api.Ok(f.Api.Patch($"/api/transactions/{row}", new { categoryId = await f.Api.Spending(), approveIfReady = true }));
        var step = approved.GetProperty("undoStepId").GetGuid();
        await f.Api.Ok(f.Api.Post($"/api/undo-steps/{step}/undo", null));
        Assert.True(Assert.Single(await PullKit.RowsAsync(app, f.Account)).NeedsApproval);
        // As the start-up step could leave it: the payee marked provisional again while its only row waits.
        await app.DbIn(async db =>
        {
            (await db.Set<Payee>().SingleAsync(p => p.Id == payee)).IsProvisional = true;
            await db.SaveChangesAsync();
        });

        await f.Api.Ok(f.Api.Post($"/api/undo-steps/{step}/redo", null));

        Assert.False(Assert.Single(await PullKit.RowsAsync(app, f.Account)).NeedsApproval);
        var stored = await PayeeAsync(app, payee);
        Assert.False(stored.IsProvisional);
        Assert.Equal(0, stored.Revision);
    }

    [Fact]
    public async Task Undoing_a_payee_change_on_a_waiting_row_points_it_back_at_its_provisional_payee()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1"));
        var row = await OnlyFedRowAsync(f);
        var raw = await FedPayeeIdAsync(f);
        var changed = await f.Api.Ok(f.Api.Patch($"/api/transactions/{row}", new { payeeName = "Invented Mart" }));
        var step = changed.GetProperty("undoStepId").GetGuid();

        await f.Api.Ok(f.Api.Post($"/api/undo-steps/{step}/undo", null));

        var restored = Assert.Single(await PullKit.RowsAsync(app, f.Account));
        Assert.Equal(raw, restored.PayeeId);
        Assert.True(restored.NeedsApproval);
        Assert.True((await PayeeAsync(app, raw)).IsProvisional);
        Assert.DoesNotContain(Raw, await AllNamesAsync(f.Api));
    }
}
