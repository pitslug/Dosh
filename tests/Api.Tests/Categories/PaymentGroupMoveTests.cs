using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budget;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// Payment groups keep only payment categories (owner, 21 December 2026; docs/SPEC.md 4.9, "Moving a category"): an ordinary
/// category is never moved or added into a card or loan payment group, and a payment category never leaves its own. A
/// category already in a payment group from before keeps reading and may move out. Each test has its own database; every name
/// is invented.
/// </summary>
public class PaymentGroupMoveTests
{
    private static async Task<(string? Code, string Detail)> RefusedAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {(int)status}, got {(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        return (body.TryGetProperty("code", out var c) ? c.GetString() : null, body.GetProperty("detail").GetString()!);
    }

    private static async Task<(Guid Group, Guid Category)> PaymentAsync(FixedDateApp app, PaymentGroupKind kind)
    {
        (Guid, Guid) found = default;
        await app.WithDbAsync(async db =>
        {
            var group = await db.Set<CategoryGroup>().SingleAsync(g => g.SystemKind == kind);
            var category = await db.Set<Category>().FirstAsync(c => c.GroupId == group.Id);
            found = (group.Id, category.Id);
        });
        return found;
    }

    private static async Task<Guid> GroupOfAsync(FixedDateApp app, Guid categoryId)
    {
        Guid group = default;
        await app.WithDbAsync(async db => group = (await db.Set<Category>().AsNoTracking().SingleAsync(c => c.Id == categoryId)).GroupId);
        return group;
    }

    private static Task<Guid> LoanAsync(FixedDateApp app, string name) =>
        app.Api.CreateAccount(name, group: "loan", openingCents: -500_000, asAt: "2026-12-01",
            loan: new { rateBasisPoints = 700, repaymentCents = 30_000, frequency = "monthly", nextDue = "2027-01-05" });

    [Fact]
    public async Task An_ordinary_category_is_not_moved_into_a_payment_group()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday card", group: "credit", asAt: "2026-12-01");
        var (payments, _) = await PaymentAsync(app, PaymentGroupKind.CardPayments);
        var home = await app.Api.CreateGroup("Home");
        var rates = await app.Api.CreateCategory(home, "Council rates");

        var (code, detail) = await RefusedAsync(await app.Api.Patch($"/api/categories/{rates}", new { groupId = payments }), HttpStatusCode.Conflict);

        Assert.Equal(CategoryService.PaymentGroupOnlyCode, code);
        Assert.Equal("Only card and loan payments go in that group.", detail);
        Assert.Equal(home, await GroupOfAsync(app, rates));
    }

    [Fact]
    public async Task An_ordinary_category_is_not_added_to_a_payment_group()
    {
        using var app = new FixedDateApp("2026-12-10");
        await LoanAsync(app, "Car loan");
        var (loans, _) = await PaymentAsync(app, PaymentGroupKind.LoanPayments);

        var (code, detail) = await RefusedAsync(await app.Api.Post("/api/categories", new { groupId = loans, name = "Tolls" }), HttpStatusCode.Conflict);

        Assert.Equal(CategoryService.PaymentGroupOnlyCode, code);
        Assert.Equal("Only card and loan payments go in that group.", detail);
        await app.WithDbAsync(async db => Assert.False(await db.Set<Category>().AnyAsync(c => c.Name == "Tolls")));
    }

    [Fact]
    public async Task A_card_payment_category_does_not_leave_its_group_for_an_ordinary_one()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Travel card", group: "credit", asAt: "2026-12-01");
        var (payments, card) = await PaymentAsync(app, PaymentGroupKind.CardPayments);
        var bills = await app.Api.CreateGroup("Bills");

        var (code, detail) = await RefusedAsync(await app.Api.Patch($"/api/categories/{card}", new { groupId = bills }), HttpStatusCode.Conflict);

        Assert.Equal(CategoryService.PaymentCategoryStaysCode, code);
        Assert.Equal("Card and loan payments stay in their own group.", detail);
        Assert.Equal(payments, await GroupOfAsync(app, card));
    }

    [Fact]
    public async Task A_card_payment_category_does_not_move_into_the_loan_payments_group()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Shop card", group: "credit", asAt: "2026-12-01");
        await LoanAsync(app, "Boat loan");
        var (payments, card) = await PaymentAsync(app, PaymentGroupKind.CardPayments);
        var (loans, _) = await PaymentAsync(app, PaymentGroupKind.LoanPayments);

        var (code, detail) = await RefusedAsync(await app.Api.Patch($"/api/categories/{card}", new { groupId = loans }), HttpStatusCode.Conflict);

        Assert.Equal(CategoryService.PaymentCategoryStaysCode, code);
        Assert.Equal("Card and loan payments stay in their own group.", detail);
        Assert.Equal(payments, await GroupOfAsync(app, card));
    }

    [Fact]
    public async Task A_loan_payment_category_does_not_leave_its_group_for_an_ordinary_one()
    {
        using var app = new FixedDateApp("2026-12-10");
        await LoanAsync(app, "Van loan");
        var (loans, loan) = await PaymentAsync(app, PaymentGroupKind.LoanPayments);
        var fees = await app.Api.CreateGroup("Fees");

        var (code, detail) = await RefusedAsync(await app.Api.Patch($"/api/categories/{loan}", new { groupId = fees }), HttpStatusCode.Conflict);

        Assert.Equal(CategoryService.PaymentCategoryStaysCode, code);
        Assert.Equal("Card and loan payments stay in their own group.", detail);
        Assert.Equal(loans, await GroupOfAsync(app, loan));
    }

    [Fact]
    public async Task An_ordinary_category_moved_by_parent_alone_under_an_old_category_in_a_payment_group_is_refused()
    {
        // No groupId is sent: the group comes from the parent, and the rule is judged after it.
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Spare card", group: "credit", asAt: "2026-12-01");
        var (payments, _) = await PaymentAsync(app, PaymentGroupKind.CardPayments);
        var old = await StoreOldAsync(app, payments, "Card extras");
        var home = await app.Api.CreateGroup("Garden");
        var mulch = await app.Api.CreateCategory(home, "Mulch");

        var (code, detail) = await RefusedAsync(await app.Api.Patch($"/api/categories/{mulch}", new { parentId = old }), HttpStatusCode.Conflict);

        Assert.Equal(CategoryService.PaymentGroupOnlyCode, code);
        Assert.Equal("Only card and loan payments go in that group.", detail);
        Assert.Equal(home, await GroupOfAsync(app, mulch));
    }

    [Fact]
    public async Task An_old_category_in_a_payment_group_moved_under_another_there_is_no_change_of_group_and_is_accepted()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Old store card", group: "credit", asAt: "2026-12-01");
        var (payments, _) = await PaymentAsync(app, PaymentGroupKind.CardPayments);
        var holder = await StoreOldAsync(app, payments, "Card costs");
        var fee = await StoreOldAsync(app, payments, "Late fee");

        await app.Api.Ok(app.Api.Patch($"/api/categories/{fee}", new { parentId = holder }));

        await app.WithDbAsync(async db => Assert.Equal(holder, (await db.Set<Category>().AsNoTracking().SingleAsync(c => c.Id == fee)).ParentId));
    }

    /// <summary>An ordinary category stored in a payment group, as data from before the rule; no write makes one now.</summary>
    private static async Task<Guid> StoreOldAsync(FixedDateApp app, Guid groupId, string name)
    {
        var id = Guid.NewGuid();
        await app.WithDbAsync(async db =>
        {
            db.Add(new Category { Id = id, GroupId = groupId, Name = name, Kind = CategoryKind.Normal, SortOrder = 20 });
            await db.SaveChangesAsync();
        });
        return id;
    }

    [Fact]
    public async Task A_payment_category_naming_its_own_group_is_no_move_and_is_accepted()
    {
        using var app = new FixedDateApp("2026-12-10");
        await LoanAsync(app, "House loan");
        var (loans, loan) = await PaymentAsync(app, PaymentGroupKind.LoanPayments);

        await app.Api.Ok(app.Api.Patch($"/api/categories/{loan}", new { groupId = loans, sortOrder = 3 }));

        Assert.Equal(loans, await GroupOfAsync(app, loan));
    }

    [Fact]
    public async Task An_ordinary_category_stored_in_a_payment_group_from_before_still_reads_and_may_move_out()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Old card", group: "credit", asAt: "2026-12-01");
        var (payments, _) = await PaymentAsync(app, PaymentGroupKind.CardPayments);
        var stray = Guid.NewGuid();
        await app.WithDbAsync(async db =>
        {
            db.Add(new Category { Id = stray, GroupId = payments, Name = "Annual fee", Kind = CategoryKind.Normal, SortOrder = 9 });
            await db.SaveChangesAsync();
        });
        var tree = await app.Api.Get("/api/categories");
        Assert.Contains(tree.EnumerateArray().Single(g => g.Id() == payments).GetProperty("categories").EnumerateArray(), c => c.Id() == stray);
        await app.Api.Get("/api/budget/2026-12");
        // Renaming it where it is is no move.
        await app.Api.Ok(app.Api.Patch($"/api/categories/{stray}", new { name = "Card fee" }));
        var fees = await app.Api.CreateGroup("Fees");

        await app.Api.Ok(app.Api.Patch($"/api/categories/{stray}", new { groupId = fees }));

        Assert.Equal(fees, await GroupOfAsync(app, stray));
    }
}
