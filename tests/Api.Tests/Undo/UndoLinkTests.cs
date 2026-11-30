using System.Text.Json;

namespace Budgeting.Api.Tests.Undo;

/// <summary>Undo puts a link back with no amount or name test (SPEC 4.14 step 8, 4.15 R2).</summary>
public class UndoLinkTests
{
    private static async Task<Guid> FoodBillAsync(UndoApp app, Guid food) =>
        (await app.Api.Ok(app.Api.Post("/api/scheduled-items", new
        {
            kind = "bill", name = "Food bill", amountCents = 4520, categoryId = food, startDate = "2026-10-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 12 },
        }))).Id();

    private static Task<JsonElement> Unlink(UndoApp app, Guid row) =>
        app.Api.Ok(app.Api.Send(HttpMethod.Patch, $"/api/transactions/{row}", """{"scheduledItemId":null}"""));

    [Fact]
    public async Task A_hand_link_outside_the_amount_band_is_put_back_by_undo()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var bill = await FoodBillAsync(app, food);
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -500, categoryId = food })).Id();
        Assert.Null((await app.RowAsync(row))!.ScheduledItemId);
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { scheduledItemId = bill, scheduledDate = "2026-11-12" }));
        var unlink = UndoApp.StepOf(await Unlink(app, row));

        await app.Undo(unlink);

        var restored = (await app.RowAsync(row))!;
        Assert.Equal(bill, restored.ScheduledItemId);
        Assert.Equal(new DateOnly(2026, 11, 12), restored.ScheduledDate);
    }

    [Fact]
    public async Task Undoing_an_unlink_of_a_history_link_puts_it_back()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var bill = await FoodBillAsync(app, food);
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-10-12", amountCents = -4520, categoryId = food })).Id();
        Assert.Equal(new DateOnly(2026, 10, 12), (await app.RowAsync(row))!.ScheduledDate);
        // With the start moved past it, 12 October is history: a pattern date before the start date.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { startDate = "2026-11-01" }));
        Assert.Equal(new DateOnly(2026, 10, 12), (await app.RowAsync(row))!.ScheduledDate);
        var unlink = UndoApp.StepOf(await Unlink(app, row));

        await app.Undo(unlink);

        var restored = (await app.RowAsync(row))!;
        Assert.Equal(bill, restored.ScheduledItemId);
        Assert.Equal(new DateOnly(2026, 10, 12), restored.ScheduledDate);
    }
}
