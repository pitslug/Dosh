using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Hiding a whole group (owner, 4 December 2026; docs/SPEC.md 4.6 "Hide a group", 4.9 "The group panel"): one write,
/// <c>POST /budget/{month}/hide-group</c>, clears every shown leaf of the group out from the viewed month on, as hiding one
/// category does, and hides every shown category in it, in one save and one undo step for the allocations. It is refused, with
/// nothing saved, when any category in it could not be hidden on its own (the monthly buffer, a payment category its guard
/// refuses, a hidden line item still holding money) or when any shown leaf is overspent. Each test has its own database;
/// today is 10 December 2026. Every name and figure is invented.
/// </summary>
public class HideGroupTests
{
    private const string Today = "2026-12-10";

    private static Task<HttpResponseMessage> HideGroup(TestApi api, string month, Guid? id) =>
        api.Post($"/api/budget/{month}/hide-group", new { groupId = id });

    private static async Task<(string? Code, string Detail)> RefusalAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {(int)status}, got {(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        return (body.TryGetProperty("code", out var c) ? c.GetString() : null, body.GetProperty("detail").GetString()!);
    }

    private static async Task<Dictionary<Guid, bool>> HiddenAsync(FixedDateApp app, params Guid[] ids)
    {
        var hidden = new Dictionary<Guid, bool>();
        await app.WithDbAsync(async db =>
        {
            foreach (var c in await db.Set<Category>().AsNoTracking().Where(c => ids.Contains(c.Id)).ToListAsync()) hidden[c.Id] = c.IsHidden;
        });
        return hidden;
    }

    private static async Task<string> AllocationsAsync(FixedDateApp app, params Guid[] ids)
    {
        var text = "";
        await app.WithDbAsync(async db => text = string.Join(";", (await db.Set<Allocation>().AsNoTracking().Where(a => ids.Contains(a.CategoryId)).ToListAsync())
            .OrderBy(a => Array.IndexOf(ids, a.CategoryId)).ThenBy(a => a.Month).Select(a => $"{Array.IndexOf(ids, a.CategoryId)}:{a.Month}={a.AmountCents}")));
        return text;
    }

    [Fact]
    public async Task Every_shown_category_is_cleared_out_from_the_viewed_month_on_and_hidden_in_one_write()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-10-01");
        var group = await app.Api.CreateGroup("Hobbies");
        var paint = await app.Api.CreateCategory(group, "Paint");
        var clay = await app.Api.CreateCategory(group, "Clay");
        await app.Allocate("2026-11", paint, 2_000);
        await app.Allocate("2026-12", paint, 3_000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-03", amountCents = -1_000, categoryId = paint });
        await app.Allocate("2027-01", clay, 4_000);
        var unallocatedBefore = (await app.Month("2026-12")).Cents("unallocatedCents");

        var answer = await app.Api.Ok(HideGroup(app.Api, "2026-12", group));

        // Paint held 2,000 carried in plus 3,000 less 1,000 spent; Clay had 4,000 in January.
        Assert.Equal(4_000, answer.Cents("returnedCents"));
        Assert.Equal(4_000, answer.Cents("laterCents"));
        Assert.Equal(2, answer.GetProperty("hiddenCount").GetInt32());
        Assert.Equal("0:202611=2000;0:202612=-1000", await AllocationsAsync(app, paint, clay));
        Assert.Equal(new Dictionary<Guid, bool> { [paint] = true, [clay] = true }, await HiddenAsync(app, paint, clay));
        var month = answer.GetProperty("month");
        Assert.Equal(unallocatedBefore + 8_000, month.Cents("unallocatedCents"));
        Assert.NotEqual(JsonValueKind.Null, answer.GetProperty("undoStepId").ValueKind);
    }

    [Fact]
    public async Task The_read_carries_what_a_hide_of_the_group_would_return_and_what_is_allocated_later()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-10-01");
        var group = await app.Api.CreateGroup("Hobbies");
        var paint = await app.Api.CreateCategory(group, "Paint");
        var clay = await app.Api.CreateCategory(group, "Clay");
        var glaze = await app.Api.CreateCategory(group, "Glaze", parentId: clay);
        await app.Allocate("2026-12", paint, 3_000);
        await app.Allocate("2027-01", glaze, 1_500);
        await app.Allocate("2027-02", glaze, -1_500);

        var read = (await app.Month("2026-12")).GetProperty("groups").EnumerateArray().Single(g => g.Id() == group);

        Assert.Equal(3_000, read.Cents("returnOnHideCents"));
        Assert.Equal(0, read.Cents("laterAllocatedCents"));
        // Judged per allocation: later allocations adding up to zero still count.
        Assert.True(read.GetProperty("hasLaterAllocations").GetBoolean());
    }

    [Fact]
    public async Task Shown_line_items_are_cleared_out_and_their_category_hidden_with_them()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-10-01");
        var group = await app.Api.CreateGroup("Home");
        var house = await app.Api.CreateCategory(group, "House");
        var repairs = await app.Api.CreateCategory(group, "Repairs", parentId: house);
        await app.Allocate("2026-12", repairs, 2_500);
        await app.Allocate("2027-03", repairs, 1_000);

        var answer = await app.Api.Ok(HideGroup(app.Api, "2026-12", group));

        Assert.Equal((2_500L, 1_000L), (answer.Cents("returnedCents"), answer.Cents("laterCents")));
        Assert.Equal("", await AllocationsAsync(app, repairs));
        // The category is hidden, which hides its line items with it; their own flag is left as it was.
        Assert.Equal(new Dictionary<Guid, bool> { [house] = true, [repairs] = false }, await HiddenAsync(app, house, repairs));
    }

    [Fact]
    public async Task Overspent_categories_are_named_and_nothing_is_saved()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-10-01");
        var group = await app.Api.CreateGroup("Hobbies");
        var paint = await app.Api.CreateCategory(group, "Paint");
        var clay = await app.Api.CreateCategory(group, "Clay");
        var wool = await app.Api.CreateCategory(group, "Wool");
        await app.Allocate("2026-12", paint, 1_000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-03", amountCents = -2_000, categoryId = clay });

        var one = await RefusalAsync(await HideGroup(app.Api, "2026-12", group), HttpStatusCode.Conflict);
        Assert.Equal(("category_overspent", "Clay is overspent by $20.00. Cover it first."), one);

        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-04", amountCents = -500, categoryId = wool });
        var two = await RefusalAsync(await HideGroup(app.Api, "2026-12", group), HttpStatusCode.Conflict);
        Assert.Equal(("category_overspent", "Clay and Wool are overspent. Cover them first."), two);

        Assert.Equal("0:202612=1000", await AllocationsAsync(app, paint, clay, wool));
        Assert.Equal(new Dictionary<Guid, bool> { [paint] = false, [clay] = false, [wool] = false }, await HiddenAsync(app, paint, clay, wool));
    }

    [Fact]
    public async Task A_group_holding_the_monthly_buffer_is_refused_with_buffer_stays_shown()
    {
        using var app = new FixedDateApp(Today);
        var group = await app.Api.CreateGroup("Spare");
        var cushion = await app.Api.CreateCategory(group, "Cushion");
        await app.Api.Ok(app.Api.Patch($"/api/categories/{cushion}", new { isMonthlyBuffer = true }));

        var refused = await RefusalAsync(await HideGroup(app.Api, "2026-12", group), HttpStatusCode.Conflict);

        Assert.Equal(("buffer_stays_shown", "Spare holds Cushion, the monthly buffer. Choose another category as the buffer, or none, before hiding the group."), refused);
        Assert.False((await HiddenAsync(app, cushion))[cushion]);
    }

    [Fact]
    public async Task The_payment_group_with_an_open_card_is_refused_by_the_payment_categorys_own_guard()
    {
        using var app = new FixedDateApp(Today);
        var card = await app.Api.CreateAccount("Wren Card", group: "credit");
        var payment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        Guid payments = default;
        await app.WithDbAsync(async db => payments = await db.Set<Category>().Where(c => c.Id == payment).Select(c => c.GroupId).SingleAsync());

        var refused = await RefusalAsync(await HideGroup(app.Api, "2026-12", payments), HttpStatusCode.Conflict);

        Assert.Equal((null, "Wren Card is the payment category of Wren Card. Close the account to hide it."), refused);
        Assert.False((await HiddenAsync(app, payment))[payment]);
    }

    [Fact]
    public async Task A_hidden_line_item_still_holding_money_is_named_and_nothing_is_saved()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-10-01");
        var group = await app.Api.CreateGroup("Home");
        var house = await app.Api.CreateCategory(group, "House");
        var garden = await app.Api.CreateCategory(group, "Garden", parentId: house);
        await app.Allocate("2026-12", garden, 700);
        await app.HideHoldingMoneyAsync(garden);

        var refused = await RefusalAsync(await HideGroup(app.Api, "2026-12", group), HttpStatusCode.Conflict);

        Assert.Equal(("line_items_hold_money", "Garden, a hidden line item of House, still holds $7.00. Show it and return its money first."), refused);
        Assert.False((await HiddenAsync(app, house))[house]);
    }

    [Fact]
    public async Task Categories_already_hidden_are_left_as_they_are_and_a_group_with_nothing_shown_changes_nothing()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-10-01");
        var group = await app.Api.CreateGroup("Old");
        var fax = await app.Api.CreateCategory(group, "Fax");
        await app.Allocate("2026-12", fax, 900);
        await app.HideHoldingMoneyAsync(fax);

        var answer = await app.Api.Ok(HideGroup(app.Api, "2026-12", group));

        Assert.Equal((0L, 0L, 0), (answer.Cents("returnedCents"), answer.Cents("laterCents"), answer.GetProperty("hiddenCount").GetInt32()));
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("undoStepId").ValueKind);
        Assert.Equal("0:202612=900", await AllocationsAsync(app, fax));

        var empty = await app.Api.CreateGroup("Nothing yet");
        var none = await app.Api.Ok(HideGroup(app.Api, "2026-12", empty));
        Assert.Equal(0, none.GetProperty("hiddenCount").GetInt32());
    }

    [Fact]
    public async Task An_unknown_group_is_404_and_a_missing_one_is_400()
    {
        using var app = new FixedDateApp(Today);
        var unknown = Guid.NewGuid();
        Assert.Equal($"There is no category group with id {unknown}.", await TestApi.Problem(await HideGroup(app.Api, "2026-12", unknown), HttpStatusCode.NotFound));
        Assert.Equal("groupId is required.", await TestApi.Problem(await HideGroup(app.Api, "2026-12", null), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task The_clear_out_is_one_undo_step_whose_undo_restores_every_allocation_and_leaves_the_group_hidden()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync(openingCents: 0);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-02", amountCents = 100_000, isIncome = true, cleared = true });
        Guid group = default;
        await app.WithDbAsync(async db => group = await db.Set<Category>().Where(c => c.Id == food).Select(c => c.GroupId).SingleAsync());
        var drinks = await app.Api.CreateCategory(group, $"Drinks {Guid.NewGuid():N}"[..14]);
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{food}", new { allocatedCents = 40_000 }));
        await app.Api.Ok(app.Api.Put($"/api/budget/2027-01/categories/{drinks}", new { allocatedCents = 5_000 }));
        async Task<string> Allocations()
        {
            var text = "";
            await app.WithDbAsync(async db => text = string.Join(";", (await db.Set<Allocation>().AsNoTracking().Where(a => a.CategoryId == food || a.CategoryId == drinks).ToListAsync())
                .OrderBy(a => a.Month).Select(a => $"{a.Month}={a.AmountCents}")));
            return text;
        }
        var before = await Allocations();
        app.Levels.Clear();

        var answer = await app.Api.Ok(HideGroup(app.Api, "2026-11", group));
        Assert.Contains(System.Data.IsolationLevel.Serializable, app.Levels.Seen);
        var step = UndoApp.StepOf(answer);
        Assert.Equal("", await Allocations());

        await app.Undo(step);
        Assert.Equal(before, await Allocations());
        var hidden = new List<bool>();
        await app.WithDbAsync(async db => hidden = await db.Set<Category>().Where(c => c.Id == food || c.Id == drinks).Select(c => c.IsHidden).ToListAsync());
        Assert.All(hidden, h => Assert.True(h));
    }

    [Fact]
    public async Task A_group_holding_a_closed_cards_payment_category_beside_a_category_with_money_is_hidden_in_one_undo_step()
    {
        using var app = new UndoApp();
        var (cash, _) = await app.HouseholdAsync();
        var card = await app.Api.CreateAccount("Kite Card", group: "credit");
        var payment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        await app.Api.Ok(app.Api.Post($"/api/accounts/{card}/close", null));
        await app.Api.Ok(app.Api.Patch($"/api/categories/{payment}", new { isHidden = false }));
        Guid payments = default;
        await app.WithDbAsync(async db => payments = await db.Set<Category>().Where(c => c.Id == payment).Select(c => c.GroupId).SingleAsync());
        // An ordinary category in a payment group is data from before payment groups kept only payment categories (owner,
        // 21 December 2026): it can no longer be added there, so it is stored directly.
        var spare = Guid.NewGuid();
        await app.WithDbAsync(async db =>
        {
            db.Add(new Category { Id = spare, GroupId = payments, Name = $"Spare {Guid.NewGuid():N}"[..14], Kind = CategoryKind.Normal, SortOrder = 9 });
            await db.SaveChangesAsync();
        });
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{spare}", new { allocatedCents = 2_500 }));
        _ = cash;

        var answer = await app.Api.Ok(HideGroup(app.Api, "2026-11", payments));

        Assert.Equal((2_500L, 2), (answer.Cents("returnedCents"), answer.GetProperty("hiddenCount").GetInt32()));
        await app.Undo(UndoApp.StepOf(answer));
        long restored = 0;
        var hidden = new List<bool>();
        await app.WithDbAsync(async db =>
        {
            restored = await db.Set<Allocation>().Where(a => a.CategoryId == spare).SumAsync(a => a.AmountCents);
            hidden = await db.Set<Category>().Where(c => c.Id == spare || c.Id == payment).Select(c => c.IsHidden).ToListAsync();
        });
        Assert.Equal(2_500, restored);
        Assert.All(hidden, h => Assert.True(h));
    }

    [Fact]
    public async Task An_allocation_step_accepts_an_account_held_at_its_closed_state_and_refuses_one_whose_closed_state_changes()
    {
        using var app = new FixedDateApp(Today);
        var card = await app.Api.CreateAccount("Kite Card", group: "credit");
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Budgeting.Api.Data.CurrentBudget>().Set(TestHost.DefaultBudgetId);
        var db = scope.ServiceProvider.GetRequiredService<Budgeting.Api.Data.AppDbContext>();
        var journal = scope.ServiceProvider.GetRequiredService<Budgeting.Api.Undo.UndoJournal>();
        var account = await db.Set<Budgeting.Api.Accounts.Account>().SingleAsync(a => a.Id == card);

        db.Entry(account).Property(a => a.IsClosed).IsModified = true;
        await journal.RecordAsync(Budgeting.Api.Undo.UndoKind.Allocation);

        account.IsClosed = !account.IsClosed;
        await Assert.ThrowsAsync<InvalidOperationException>(() => journal.RecordAsync(Budgeting.Api.Undo.UndoKind.Allocation));
    }

    [Fact]
    public async Task Every_allocation_it_changes_is_listed_as_returned_on_hide()
    {
        using var app = new FixedDateApp(Today);
        var group = await app.Api.CreateGroup("Hobbies");
        var paint = await app.Api.CreateCategory(group, "Paint");
        await app.Allocate("2027-01", paint, 2_000);

        await app.Api.Ok(HideGroup(app.Api, "2026-12", group));

        var january = (await app.Api.Get($"/api/budget/2027-01/categories/{paint}/moves")).GetProperty("lines").EnumerateArray().First();
        Assert.Equal(("returnedOnHide", 2_000L, 0L), (january.Str("kind"), january.Cents("beforeCents"), january.Cents("afterCents")));
    }
}
