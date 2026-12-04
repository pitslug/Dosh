using System.Net;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Payees;

/// <summary>Managing payees (docs/SPEC.md 4.12): names, rename, merge, delete and other names. All names are invented.</summary>
public class PayeeManagementTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private async Task<Guid> EntryAsync(TestApi api, Guid account, string payee, long amount = -1000, Guid? categoryId = null, string date = "2026-11-05") =>
        (await api.CreateTransaction(new { accountId = account, date, amountCents = amount, payeeName = payee, categoryId = categoryId ?? await api.Spending() })).Id();

    private static async Task<JsonElement> AllAsync(TestApi api) => await api.Get("/api/payees/all");

    private static async Task<JsonElement> PayeeAsync(TestApi api, Guid id) => (await AllAsync(api)).EnumerateArray().Single(p => p.Id() == id);

    private static async Task<Guid> PayeeIdAsync(TestApi api, string name) =>
        (await api.Get("/api/payees?query=" + Uri.EscapeDataString(name))).EnumerateArray().Single(p => p.Str("name") == name).Id();

    private static async Task<List<Guid>> FoundByAsync(TestApi api, string query) =>
        (await api.Get("/api/payees?query=" + Uri.EscapeDataString(query))).EnumerateArray().Select(p => p.Id()).ToList();

    private static List<string> OtherNames(JsonElement payee) =>
        payee.GetProperty("otherNames").EnumerateArray().Select(n => n.Str("name")!).ToList();

    private async Task<Dictionary<Guid, (int Revision, Guid? PayeeId)>> RowsAsync(Guid account)
    {
        var rows = new Dictionary<Guid, (int, Guid?)>();
        await host.WithDbAsync(async db => rows = await db.Set<Transaction>().Where(t => t.AccountId == account)
            .ToDictionaryAsync(t => t.Id, t => (t.Revision, t.PayeeId)));
        return rows;
    }

    // ---------------------------------------------------------------- names

    [Fact]
    public async Task The_same_name_cannot_belong_to_two_payees_in_a_budget_but_can_in_two_budgets()
    {
        var account = await _api.CreateAccount("Names Cash");
        await EntryAsync(_api, account, "Numbat Nursery");
        await EntryAsync(_api, account, "Quoll Quarry");
        var numbat = await PayeeIdAsync(_api, "Numbat Nursery");
        var quoll = await PayeeIdAsync(_api, "Quoll Quarry");

        var refused = await _api.Patch($"/api/payees/{quoll}", new { name = "NUMBAT nursery" });
        Assert.Contains("merge", await TestApi.Problem(refused, HttpStatusCode.Conflict), StringComparison.OrdinalIgnoreCase);

        var other = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, BudgetKit.Name("Names Other")));
        var otherAccount = await other.CreateAccount("Names Other Cash");
        await EntryAsync(other, otherAccount, "Numbat Nursery");
        var there = await PayeeIdAsync(other, "Numbat Nursery");
        Assert.NotEqual(numbat, there);
        Assert.Equal([numbat], await FoundByAsync(_api, "Numbat Nursery"));
    }

    [Fact]
    public async Task Get_all_counts_a_split_parent_once_and_its_lines_not_at_all()
    {
        var account = await _api.CreateAccount("Count Cash");
        var food = await _api.NewCategory("Count Food");
        var fuel = await _api.NewCategory("Count Fuel");
        await EntryAsync(_api, account, "Echidna Emporium", categoryId: food);
        await _api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-06", amountCents = -3000, payeeName = "Echidna Emporium",
            splits = new[] { new { categoryId = food, amountCents = -2000 }, new { categoryId = fuel, amountCents = -1000 } },
        });

        var payee = await PayeeAsync(_api, await PayeeIdAsync(_api, "Echidna Emporium"));

        Assert.Equal(2, payee.GetProperty("transactionCount").GetInt32());
        Assert.Equal(food, payee.GetProperty("lastCategoryId").GetGuid());
        Assert.Empty(OtherNames(payee));
    }

    [Fact]
    public async Task One_ingest_batch_carrying_the_same_new_payee_name_twice_creates_one_payee()
    {
        var account = await _api.CreateAccount("Batch Cash");

        await _api.Ingest(account,
            new { importId = "batch:1", date = "2026-11-05", amountCents = -100, payeeName = "Platypus Petrol" },
            new { importId = "batch:2", date = "2026-11-06", amountCents = -200, payeeName = "PLATYPUS  petrol" });

        Assert.Single(await FoundByAsync(_api, "Platypus Petrol"));
        var rows = await RowsAsync(account);
        Assert.Single(rows.Values.Select(r => r.PayeeId).Distinct());
    }

    // ---------------------------------------------------------------- rename

    [Fact]
    public async Task After_a_rename_the_old_name_still_finds_the_payee_and_new_rows_under_it_land_on_it()
    {
        var account = await _api.CreateAccount("Rename Cash");
        var first = await EntryAsync(_api, account, "Bilby Bakery");
        var bilby = await PayeeIdAsync(_api, "Bilby Bakery");
        var before = await RowsAsync(account);

        var renamed = await _api.Ok(_api.Patch($"/api/payees/{bilby}", new { name = "Bilby Bread Co" }));

        Assert.Equal(("Bilby Bread Co", bilby), (renamed.Str("name"), renamed.Id()));
        Assert.Equal(["Bilby Bakery"], OtherNames(renamed));
        Assert.Equal([bilby], await FoundByAsync(_api, "bilby bakery"));
        Assert.Equal("Bilby Bread Co", (await _api.Transaction(account, first)).Str("payeeName"));

        var typed = await EntryAsync(_api, account, "BILBY BAKERY");
        var ingested = (await _api.Ingest(account, new { importId = "rename:1", date = "2026-11-07", amountCents = -500, payeeName = "Bilby  Bakery" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();
        var after = await RowsAsync(account);
        Assert.Equal(bilby, after[typed].PayeeId);
        Assert.Equal(bilby, after[ingested].PayeeId);
        // No transaction row changed: rows point at the payee by id.
        Assert.Equal(before[first], after[first]);
    }

    [Fact]
    public async Task Renaming_onto_another_payees_name_or_other_name_is_refused()
    {
        var account = await _api.CreateAccount("Rename Clash Cash");
        await EntryAsync(_api, account, "Wallaby Wash");
        await EntryAsync(_api, account, "Possum Pies");
        var wallaby = await PayeeIdAsync(_api, "Wallaby Wash");
        var possum = await PayeeIdAsync(_api, "Possum Pies");
        await _api.Ok(_api.Patch($"/api/payees/{wallaby}", new { name = "Wallaby Wash and Dry" }));

        await TestApi.Problem(await _api.Patch($"/api/payees/{possum}", new { name = "wallaby wash and dry" }), HttpStatusCode.Conflict);
        await TestApi.Problem(await _api.Patch($"/api/payees/{possum}", new { name = "Wallaby Wash" }), HttpStatusCode.Conflict);
        Assert.Equal("Possum Pies", (await PayeeAsync(_api, possum)).Str("name"));
    }

    [Fact]
    public async Task A_change_of_case_or_spacing_only_adds_no_name()
    {
        var account = await _api.CreateAccount("Rename Case Cash");
        await EntryAsync(_api, account, "dingo diner");
        var dingo = await PayeeIdAsync(_api, "dingo diner");

        var renamed = await _api.Ok(_api.Patch($"/api/payees/{dingo}", new { name = "  Dingo  Diner " }));

        Assert.Equal("Dingo Diner", renamed.Str("name"));
        Assert.Empty(OtherNames(renamed));
        await host.WithDbAsync(async db => Assert.Equal(1, await db.Set<PayeeName>().CountAsync(n => n.PayeeId == dingo)));
    }

    [Fact]
    public async Task A_rename_stores_the_name_as_entry_does_with_repeated_spaces_kept_to_one()
    {
        var account = await _api.CreateAccount("Rename Spacing Cash");
        await EntryAsync(_api, account, "Quokka   Quilts");
        var entered = await PayeeIdAsync(_api, "Quokka Quilts");
        await EntryAsync(_api, account, "Quokka Rugs");
        var renamedId = await PayeeIdAsync(_api, "Quokka Rugs");

        var renamed = await _api.Ok(_api.Patch($"/api/payees/{renamedId}", new { name = "  Quokka    Mats  " }));

        Assert.Equal("Quokka Mats", renamed.Str("name"));
        Assert.Equal("Quokka Quilts", (await PayeeAsync(_api, entered)).Str("name"));
        await host.WithDbAsync(async db => Assert.Equal("Quokka Mats",
            (await db.Set<PayeeName>().SingleAsync(n => n.PayeeId == renamedId && n.NormalisedName == "QUOKKA MATS")).Name));
    }

    [Fact]
    public async Task Typing_another_name_of_the_same_payee_on_a_row_is_not_a_payee_change_and_leaves_its_suggested_category()
    {
        var account = await _api.CreateAccount("Remember Cash");
        var food = await _api.NewCategory("Remember Food");
        var fuel = await _api.NewCategory("Remember Fuel");
        var row = await EntryAsync(_api, account, "Wren Wholesale", categoryId: food);
        var wren = await PayeeIdAsync(_api, "Wren Wholesale");
        await _api.Ok(_api.Patch($"/api/payees/{wren}", new { name = "Wren Traders", lastCategoryId = fuel }));

        await _api.Ok(_api.Patch($"/api/transactions/{row}", new { payeeName = "wren wholesale" }));
        Assert.Equal(fuel, (await PayeeAsync(_api, wren)).GetProperty("lastCategoryId").GetGuid());

        // A real change of payee still teaches the new payee the row's category.
        await _api.Ok(_api.Patch($"/api/transactions/{row}", new { payeeName = "Robin Retail" }));
        Assert.Equal(food, (await PayeeAsync(_api, await PayeeIdAsync(_api, "Robin Retail"))).GetProperty("lastCategoryId").GetGuid());
    }

    [Fact]
    public async Task Removing_a_name_that_belongs_to_another_payee_of_the_budget_answers_404()
    {
        var account = await _api.CreateAccount("Names Mixup Cash");
        await EntryAsync(_api, account, "Heron Hats");
        await EntryAsync(_api, account, "Egret Eggs");
        var heron = await PayeeIdAsync(_api, "Heron Hats");
        var egret = await PayeeIdAsync(_api, "Egret Eggs");
        var egretOld = (await _api.Ok(_api.Patch($"/api/payees/{egret}", new { name = "Egret Eggery" }))).GetProperty("otherNames")[0].Id();

        await TestApi.Problem(await _api.Delete($"/api/payees/{heron}/names/{egretOld}"), HttpStatusCode.NotFound);
        Assert.Equal(["Egret Eggs"], OtherNames(await PayeeAsync(_api, egret)));
    }

    [Fact]
    public async Task Renaming_A_to_B_back_to_A_then_to_C_all_succeed_and_change_no_transaction()
    {
        var account = await _api.CreateAccount("Rename Chain Cash");
        await EntryAsync(_api, account, "Galah Garage");
        var galah = await PayeeIdAsync(_api, "Galah Garage");
        var before = await RowsAsync(account);

        await _api.Ok(_api.Patch($"/api/payees/{galah}", new { name = "Galah Motors" }));
        var back = await _api.Ok(_api.Patch($"/api/payees/{galah}", new { name = "Galah Garage" }));
        Assert.Equal(["Galah Motors"], OtherNames(back));
        var third = await _api.Ok(_api.Patch($"/api/payees/{galah}", new { name = "Galah Auto" }));

        Assert.Equal("Galah Auto", third.Str("name"));
        Assert.Equal(["Galah Garage", "Galah Motors"], OtherNames(third).Order(StringComparer.Ordinal));
        Assert.Equal(before, await RowsAsync(account));
    }

    [Fact]
    public async Task A_rename_to_a_blank_or_too_long_name_is_refused()
    {
        var account = await _api.CreateAccount("Rename Blank Cash");
        await EntryAsync(_api, account, "Emu Electrics");
        var emu = await PayeeIdAsync(_api, "Emu Electrics");

        await TestApi.Problem(await _api.Patch($"/api/payees/{emu}", new { name = "   " }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await _api.Patch($"/api/payees/{emu}", new { name = new string('e', FieldLimits.Name + 1) }), HttpStatusCode.BadRequest);
    }

    // ---------------------------------------------------------------- suggested category

    [Fact]
    public async Task The_suggested_category_can_be_set_and_cleared_and_must_be_a_leaf_of_this_budget()
    {
        var account = await _api.CreateAccount("Suggest Cash");
        await EntryAsync(_api, account, "Koala Kitchen");
        var koala = await PayeeIdAsync(_api, "Koala Kitchen");
        var food = await _api.NewCategory("Suggest Food");
        var group = await _api.CreateGroup("Suggest Group");
        var parent = await _api.CreateCategory(group, "Suggest Parent");
        await _api.CreateCategory(group, "Suggest Item", parentId: parent);

        Assert.Equal(food, (await _api.Ok(_api.Patch($"/api/payees/{koala}", new { lastCategoryId = food }))).GetProperty("lastCategoryId").GetGuid());
        await TestApi.Problem(await _api.Patch($"/api/payees/{koala}", new { lastCategoryId = parent }), HttpStatusCode.BadRequest);
        Assert.Equal(JsonValueKind.Null,
            (await _api.Ok(_api.Patch($"/api/payees/{koala}", new { lastCategoryId = (Guid?)null }))).GetProperty("lastCategoryId").ValueKind);
    }

    // ---------------------------------------------------------------- merge

    [Fact]
    public async Task A_merge_moves_every_row_and_split_line_including_reconciled_ones_and_deletes_the_first_payee()
    {
        var account = await _api.CreateAccount("Merge Cash", openingCents: 100000);
        var food = await _api.NewCategory("Merge Food");
        var fuel = await _api.NewCategory("Merge Fuel");
        var reconciled = await EntryAsync(_api, account, "Old Wombat Store", -1000, food);
        await _api.Ok(_api.Patch($"/api/transactions/{reconciled}", new { cleared = true }));
        await _api.Ok(_api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = 99000 }));
        var split = (await _api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-06", amountCents = -3000, payeeName = "Old Wombat Store",
            splits = new[] { new { categoryId = food, amountCents = -2000 }, new { categoryId = fuel, amountCents = -1000 } },
        })).Id();
        var untouched = await EntryAsync(_api, account, "Wombat Store", -700, fuel);
        var old = await PayeeIdAsync(_api, "Old Wombat Store");
        var target = await PayeeIdAsync(_api, "Wombat Store");
        await _api.Ok(_api.Patch($"/api/payees/{old}", new { name = "Old Wombat Shop" })); // so it has an other name too
        var before = await RowsAsync(account);

        var merged = await _api.Ok(_api.Post($"/api/payees/{old}/merge", new { intoId = target }));

        Assert.Equal(("Wombat Store", target), (merged.Str("name"), merged.Id()));
        Assert.Equal(["Old Wombat Shop", "Old Wombat Store"], OtherNames(merged).Order(StringComparer.Ordinal));
        Assert.Equal(3, merged.GetProperty("transactionCount").GetInt32());
        Assert.DoesNotContain((await AllAsync(_api)).EnumerateArray(), p => p.Id() == old);
        Assert.Equal([target], await FoundByAsync(_api, "Old Wombat Store"));
        Assert.Equal([target], await FoundByAsync(_api, "Old Wombat Shop"));

        var after = await RowsAsync(account);
        var moved = before.Where(r => r.Value.PayeeId == old).Select(r => r.Key).ToHashSet();
        Assert.Equal(4, moved.Count); // the reconciled row, the split parent and its two lines
        Assert.Contains(reconciled, moved);
        Assert.Contains(split, moved);
        foreach (var (id, row) in after)
        {
            if (moved.Contains(id)) Assert.Equal((target, before[id].Revision + 1), (row.PayeeId, row.Revision));
            else Assert.Equal(before[id], row);
        }
        Assert.Equal(target, after[untouched].PayeeId);
        Assert.Equal("reconciled", (await _api.Transaction(account, reconciled)).Str("state"));
    }

    [Fact]
    public async Task A_merge_keeps_the_second_payees_suggested_category_or_takes_the_firsts_if_it_has_none()
    {
        var account = await _api.CreateAccount("Merge Suggest Cash");
        var food = await _api.NewCategory("Merge Suggest Food");
        var fuel = await _api.NewCategory("Merge Suggest Fuel");
        await EntryAsync(_api, account, "Ibis Inn", categoryId: food);
        await EntryAsync(_api, account, "Ibis Hotel", categoryId: fuel);
        await EntryAsync(_api, account, "Ibis Motel", categoryId: food);
        var inn = await PayeeIdAsync(_api, "Ibis Inn");
        var hotel = await PayeeIdAsync(_api, "Ibis Hotel");
        var motel = await PayeeIdAsync(_api, "Ibis Motel");

        var kept = await _api.Ok(_api.Post($"/api/payees/{inn}/merge", new { intoId = hotel }));
        Assert.Equal(fuel, kept.GetProperty("lastCategoryId").GetGuid());

        await _api.Ok(_api.Patch($"/api/payees/{hotel}", new { lastCategoryId = (Guid?)null }));
        var taken = await _api.Ok(_api.Post($"/api/payees/{motel}/merge", new { intoId = hotel }));
        Assert.Equal(food, taken.GetProperty("lastCategoryId").GetGuid());
    }

    [Fact]
    public async Task Merging_into_itself_or_into_another_budgets_payee_is_refused()
    {
        var account = await _api.CreateAccount("Merge Refuse Cash");
        await EntryAsync(_api, account, "Lyrebird Laundry");
        var lyrebird = await PayeeIdAsync(_api, "Lyrebird Laundry");
        var other = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, BudgetKit.Name("Merge Other")));
        await EntryAsync(other, await other.CreateAccount("Merge Other Cash"), "Lyrebird Laundry");
        var foreign = await PayeeIdAsync(other, "Lyrebird Laundry");

        await TestApi.Problem(await _api.Post($"/api/payees/{lyrebird}/merge", new { intoId = lyrebird }), HttpStatusCode.BadRequest);
        var toForeign = await _api.Post($"/api/payees/{lyrebird}/merge", new { intoId = foreign });
        var toUnknown = await _api.Post($"/api/payees/{lyrebird}/merge", new { intoId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.NotFound, toForeign.StatusCode);
        Assert.Equal(await BudgetKit.RefusalAsync(toUnknown), await BudgetKit.RefusalAsync(toForeign));
        Assert.Equal([lyrebird], await FoundByAsync(_api, "Lyrebird Laundry"));
    }

    [Fact]
    public async Task A_reconciled_rows_payee_still_cannot_be_changed_by_hand()
    {
        var account = await _api.CreateAccount("Reconciled Payee Cash");
        var id = await EntryAsync(_api, account, "Cassowary Cafe");
        await _api.Ok(_api.Patch($"/api/transactions/{id}", new { cleared = true }));
        await _api.Ok(_api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = -1000 }));

        await TestApi.Problem(await _api.Patch($"/api/transactions/{id}", new { payeeName = "Someone Else" }), HttpStatusCode.Conflict);
        Assert.Equal("Cassowary Cafe", (await _api.Transaction(account, id)).Str("payeeName"));
    }

    // ---------------------------------------------------------------- delete and other names

    [Fact]
    public async Task Delete_is_refused_while_a_transaction_uses_the_payee_and_removes_its_names_when_nothing_does()
    {
        var account = await _api.CreateAccount("Delete Cash");
        var row = await EntryAsync(_api, account, "Pelican Plumbing");
        var pelican = await PayeeIdAsync(_api, "Pelican Plumbing");
        await _api.Ok(_api.Patch($"/api/payees/{pelican}", new { name = "Pelican Pipes" }));

        Assert.Contains("merge", await TestApi.Problem(await _api.Delete($"/api/payees/{pelican}"), HttpStatusCode.Conflict), StringComparison.OrdinalIgnoreCase);

        Assert.Equal(HttpStatusCode.OK, (await _api.Delete($"/api/transactions/{row}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _api.Delete($"/api/payees/{pelican}")).StatusCode);
        Assert.Empty(await FoundByAsync(_api, "Pelican"));
        await host.WithDbAsync(async db => Assert.False(await db.Set<PayeeName>().AnyAsync(n => n.PayeeId == pelican)));
    }

    [Fact]
    public async Task A_split_line_alone_keeps_a_payee_from_being_deleted()
    {
        var account = await _api.CreateAccount("Delete Split Cash");
        var food = await _api.NewCategory("Delete Split Food");
        var parent = (await _api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-06", amountCents = -3000, payeeName = "Gecko Grocer",
            splits = new[] { new { categoryId = food, amountCents = -3000 } },
        })).Id();
        var gecko = await PayeeIdAsync(_api, "Gecko Grocer");
        // Only the line still names the payee.
        await host.WithDbAsync(async db =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == parent);
            row.PayeeId = null;
            await db.SaveChangesAsync();
        });

        await TestApi.Problem(await _api.Delete($"/api/payees/{gecko}"), HttpStatusCode.Conflict);
    }

    // ---------------------------------------------------------------- delete unused

    /// <summary>A payee that a row named once and no longer does: the row is entered, then deleted.</summary>
    private async Task<Guid> UnusedPayeeAsync(TestApi api, Guid account, string name)
    {
        var row = await EntryAsync(api, account, name);
        Assert.Equal(HttpStatusCode.OK, (await api.Delete($"/api/transactions/{row}")).StatusCode);
        return await PayeeIdAsync(api, name);
    }

    [Fact]
    public async Task Delete_unused_removes_every_payee_no_row_names_with_its_names_and_says_how_many()
    {
        var api = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, BudgetKit.Name("Unused")));
        var cash = await api.CreateAccount("Unused Cash");
        var closed = await api.CreateAccount("Unused Closed Cash", openingCents: 1000);
        var food = await api.NewCategory("Unused Food");

        await EntryAsync(api, cash, "Kept Plain");
        var reconciledRow = (await api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -2000, payeeName = "Kept Reconciled", categoryId = food, cleared = true })).Id();
        await api.Ok(api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = -2000 }));
        await EntryAsync(api, closed, "Kept On Closed");
        await api.Ok(api.Post($"/api/accounts/{closed}/close", null));
        var lineParent = (await api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-06", amountCents = -3000, payeeName = "Kept By Line",
            splits = new[] { new { categoryId = food, amountCents = -3000 } },
        })).Id();
        await host.WithDbAsync(async db =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == lineParent);
            row.PayeeId = null; // only the line still names the payee
            await db.SaveChangesAsync();
        }, api.BudgetId);
        var keptByLine = await PayeeIdAsync(api, "Kept By Line");

        var goneA = await UnusedPayeeAsync(api, cash, "Gone Galah");
        await api.Ok(api.Patch($"/api/payees/{goneA}", new { name = "Gone Galah Garden" }));
        var goneB = await UnusedPayeeAsync(api, cash, "Gone Gannet");

        var other = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, BudgetKit.Name("Unused Other")));
        var theirs = await UnusedPayeeAsync(other, await other.CreateAccount("Unused Other Cash"), "Gone Galah");

        var answer = await api.Ok(api.Post("/api/payees/delete-unused", new { expectedCount = 2 }));

        Assert.Equal(2, answer.GetProperty("deletedCount").GetInt32());
        var left = (await AllAsync(api)).EnumerateArray().Select(p => p.Str("name")).ToList();
        Assert.Equal(["Kept By Line", "Kept On Closed", "Kept Plain", "Kept Reconciled"], left);
        Assert.Contains(keptByLine, (await AllAsync(api)).EnumerateArray().Select(p => p.Id()));
        Assert.Equal("reconciled", (await api.Transaction(cash, reconciledRow)).Str("state"));
        await host.WithDbAsync(async db =>
        {
            Assert.False(await db.Set<Payee>().IgnoreQueryFilters().AnyAsync(p => p.Id == goneA || p.Id == goneB));
            Assert.False(await db.Set<PayeeName>().IgnoreQueryFilters().AnyAsync(n => n.PayeeId == goneA || n.PayeeId == goneB));
        });
        Assert.Equal([theirs], await FoundByAsync(other, "Gone Galah"));
    }

    [Fact]
    public async Task Delete_unused_marks_every_name_of_its_payees_deleted_in_the_same_save_as_the_payee()
    {
        // The database's cascade would take the names anyway, so the save itself is watched: every name of the payee is
        // deleted in the save that deletes the payee, not left to the database. What this shows is that the names are loaded
        // and tracked before that save; EF Core marks a tracked name Deleted as soon as its payee is removed (cascade
        // timing Immediate), so whether the code also removes them itself (RemoveRange) cannot be seen from outside.
        var watch = new Budgeting.Api.Tests.Ingest.RaceBeforeSave();
        using var own = new TestHost();
        own.Interceptors.Add(watch);
        var api = new TestApi(own.CreateClient());
        var cash = await api.CreateAccount("Watched Cash");
        var gone = await UnusedPayeeAsync(api, cash, "Watched Wren");
        await api.Ok(api.Patch($"/api/payees/{gone}", new { name = "Watched Wren Woods" }));
        var names = new List<Guid>();
        await own.WithDbAsync(async db => names = await db.Set<PayeeName>().Where(n => n.PayeeId == gone).Select(n => n.Id).ToListAsync());
        Assert.NotEmpty(names);
        var removed = new List<Guid>();
        watch.When = db =>
        {
            if (db.ChangeTracker.Entries<Payee>().Any(e => e.State == EntityState.Deleted))
                removed.AddRange(db.ChangeTracker.Entries<PayeeName>().Where(e => e.State == EntityState.Deleted).Select(e => e.Entity.Id));
            return false;
        };
        watch.Race = () => Task.CompletedTask; // never run: When only watches

        Assert.Equal(1, (await api.Ok(api.Post("/api/payees/delete-unused", new { expectedCount = 1 }))).GetProperty("deletedCount").GetInt32());

        Assert.Equal(names.Order(), removed.Order());
    }

    [Fact]
    public async Task Delete_unused_with_nothing_unused_deletes_nothing_and_says_none()
    {
        var api = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, BudgetKit.Name("Nothing Unused")));
        await EntryAsync(api, await api.CreateAccount("Nothing Unused Cash"), "Busy Bowerbird");

        var answer = await api.Ok(api.Post("/api/payees/delete-unused", new { expectedCount = 0 }));

        Assert.Equal(0, answer.GetProperty("deletedCount").GetInt32());
        Assert.Single((await AllAsync(api)).EnumerateArray());
    }

    [Fact]
    public async Task Delete_unused_whose_count_is_not_the_lists_is_refused_and_deletes_nothing()
    {
        // The list said one; another device's delete of a transaction has made a second payee unused since.
        var api = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, BudgetKit.Name("Unused Count")));
        var cash = await api.CreateAccount("Unused Count Cash");
        await UnusedPayeeAsync(api, cash, "Count Currawong");
        await UnusedPayeeAsync(api, cash, "Count Cockatoo");

        var response = await api.Post("/api/payees/delete-unused", new { expectedCount = 1 });

        var detail = await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.Equal("The unused payees changed since the list was read: 2 are unused now, not 1. Nothing was deleted; check the list and try again.", detail);
        Assert.Equal(PayeeService.UnusedCountChangedCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString());
        Assert.Equal(2, (await AllAsync(api)).EnumerateArray().Count());
    }

    [Fact]
    public async Task Delete_unused_without_the_lists_count_is_refused()
    {
        var api = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, BudgetKit.Name("Unused No Count")));
        await UnusedPayeeAsync(api, await api.CreateAccount("Unused No Count Cash"), "Countless Corella");

        var detail = await TestApi.Problem(await api.Post("/api/payees/delete-unused", null), HttpStatusCode.BadRequest);

        Assert.Equal("Send the number of unused payees the list showed (expectedCount).", detail);
        Assert.Single((await AllAsync(api)).EnumerateArray());
    }

    [Fact]
    public async Task The_payee_list_says_which_payees_no_row_names_by_the_rule_delete_uses()
    {
        var api = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, BudgetKit.Name("Unused Flag")));
        var cash = await api.CreateAccount("Unused Flag Cash");
        var food = await api.NewCategory("Unused Flag Food");
        await EntryAsync(api, cash, "Flag Used");
        var unused = await UnusedPayeeAsync(api, cash, "Flag Unused");
        var lineParent = (await api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-06", amountCents = -3000, payeeName = "Flag Line",
            splits = new[] { new { categoryId = food, amountCents = -3000 } },
        })).Id();
        await host.WithDbAsync(async db =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == lineParent);
            row.PayeeId = null;
            await db.SaveChangesAsync();
        }, api.BudgetId);

        var all = (await AllAsync(api)).EnumerateArray().ToDictionary(p => p.Str("name")!);

        Assert.False(all["Flag Used"].GetProperty("unused").GetBoolean());
        Assert.True(all["Flag Unused"].GetProperty("unused").GetBoolean());
        // The split's parent no longer names it, so it counts no transaction, yet its line still uses it.
        Assert.Equal((0, false), (all["Flag Line"].GetProperty("transactionCount").GetInt32(), all["Flag Line"].GetProperty("unused").GetBoolean()));
        Assert.True((await api.Ok(api.Patch($"/api/payees/{unused}", new { name = "Flag Unused Still" }))).GetProperty("unused").GetBoolean());
    }

    [Fact]
    public async Task Removing_an_other_name_frees_it_to_make_a_new_payee_and_the_own_name_cannot_be_removed()
    {
        var account = await _api.CreateAccount("Other Name Cash");
        await EntryAsync(_api, account, "Kookaburra Kiosk");
        var kiosk = await PayeeIdAsync(_api, "Kookaburra Kiosk");
        var renamed = await _api.Ok(_api.Patch($"/api/payees/{kiosk}", new { name = "Kookaburra Corner" }));
        var oldName = renamed.GetProperty("otherNames")[0].Id();
        Guid ownName = Guid.Empty;
        await host.WithDbAsync(async db => ownName = (await db.Set<PayeeName>().SingleAsync(n => n.PayeeId == kiosk && n.Id != oldName)).Id);

        await TestApi.Problem(await _api.Delete($"/api/payees/{kiosk}/names/{ownName}"), HttpStatusCode.Conflict);
        var after = await _api.Ok(_api.Delete($"/api/payees/{kiosk}/names/{oldName}"));
        Assert.Empty(OtherNames(after));

        var row = await EntryAsync(_api, account, "Kookaburra Kiosk");
        var fresh = (await RowsAsync(account))[row].PayeeId;
        Assert.NotNull(fresh);
        Assert.NotEqual(kiosk, fresh);
    }

    [Fact]
    public async Task Another_budgets_name_or_category_answers_as_an_unknown_id()
    {
        var account = await _api.CreateAccount("Isolation Cash");
        await EntryAsync(_api, account, "Bandicoot Books");
        var mine = await PayeeIdAsync(_api, "Bandicoot Books");
        var other = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, BudgetKit.Name("Isolation Other")));
        await EntryAsync(other, await other.CreateAccount("Isolation Other Cash"), "Bandicoot Books");
        var theirs = await PayeeIdAsync(other, "Bandicoot Books");
        var renamed = await other.Ok(other.Patch($"/api/payees/{theirs}", new { name = "Bandicoot Bookshop" }));
        var theirName = renamed.GetProperty("otherNames")[0].Id();
        var theirCategory = await other.NewCategory("Isolation Other Food");

        Assert.Equal(await BudgetKit.RefusalAsync(await _api.Delete($"/api/payees/{mine}/names/{Guid.NewGuid()}")),
            await BudgetKit.RefusalAsync(await _api.Delete($"/api/payees/{mine}/names/{theirName}")));
        Assert.Equal(await BudgetKit.RefusalAsync(await _api.Patch($"/api/payees/{mine}", new { lastCategoryId = Guid.NewGuid() })),
            await BudgetKit.RefusalAsync(await _api.Patch($"/api/payees/{mine}", new { lastCategoryId = theirCategory })));
        Assert.Equal(["Bandicoot Books"], OtherNames(await PayeeAsync(other, theirs)));
    }
}
