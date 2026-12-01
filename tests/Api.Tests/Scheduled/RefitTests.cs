using System.Net;
using System.Text.Json;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Scheduled;

/// <summary>Re-fitting an item's links when its schedule, start date, kind, category or account changes (SPEC 4.15 R5).</summary>
public class RefitTests
{
    private static async Task<(FixedDateApp App, Guid Cash, Guid Category, Guid Bill)> MonthlyAsync(string today, string start, long cents = 8000, int day = 14,
        params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors)
    {
        var app = new FixedDateApp(today, interceptors);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 10000000, asAt: "2026-01-01");
        var category = await app.Category("Phone");
        var bill = await app.MonthlyBill("Phone", category, cents, day, start, cash);
        return (app, cash, category, bill);
    }

    private static Task<JsonElement> MoveDay(FixedDateApp app, Guid bill, int day) =>
        app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = OccurrenceKit.MonthlyOn(day) }));

    [Fact]
    public async Task Moving_a_bills_day_moves_its_payments()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-12-01", "2026-09-14");
        using var _ = app;
        var rows = new List<Guid>();
        foreach (var date in new[] { "2026-09-14", "2026-10-14", "2026-11-14" }) rows.Add(await app.Payment(cash, phone, date, 8000));
        var settledBefore = await app.SettledCount(bill);

        await MoveDay(app, bill, 15);

        Assert.Equal(settledBefore, await app.SettledCount(bill));
        Assert.Equal(8000, (await app.Month("2026-12")).Figures(phone).Cents("neededCents"));
        var links = new List<string?>();
        foreach (var row in rows) links.Add(await app.LinkOf(cash, row));
        Assert.Equal(["2026-09-15", "2026-10-15", "2026-11-15"], links);
        Assert.Equal("2026-12-15", (await app.Item(bill)).Str("nextDue"));
    }

    [Fact]
    public async Task A_hand_link_outside_the_amount_band_survives_moving_the_bills_day()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-12-01", "2026-09-14");
        using var _ = app;
        var small = await app.Payment(cash, phone, "2026-11-14", 1000);
        Assert.Null(await app.LinkOf(cash, small));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{small}", new { scheduledItemId = bill, scheduledDate = "2026-11-14" }));

        await MoveDay(app, bill, 15);

        Assert.Equal("2026-11-15", await app.LinkOf(cash, small));
    }

    [Fact]
    public async Task A_link_made_before_the_upgrade_outside_the_band_survives_an_unrelated_edit_of_the_item()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-12-01", "2026-09-14");
        using var _ = app;
        var other = await app.Api.CreateAccount("Second Cash", asAt: "2026-01-01");
        var small = await app.Payment(cash, phone, "2026-11-14", 1000);
        await app.StoreLink(small, bill, "2026-11-14");

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { name = "Phone plan", amountCents = 9000 }));
        Assert.Equal("2026-11-14", await app.LinkOf(cash, small));
        // A change of account re-fits; the row still fits and its date is still an occurrence, so it stays.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { accountId = other }));
        Assert.Equal("2026-11-14", await app.LinkOf(cash, small));
    }

    [Fact]
    public async Task Moving_the_start_date_forward_keeps_earlier_payments_as_history_and_settles_nothing_new()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-12-01", "2026-09-14");
        using var _ = app;
        var september = await app.Payment(cash, phone, "2026-09-14", 8000);
        var october = await app.Payment(cash, phone, "2026-10-14", 8000);

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { startDate = "2026-11-01" }));

        Assert.Equal("2026-09-14", await app.LinkOf(cash, september));
        Assert.Equal("2026-10-14", await app.LinkOf(cash, october));
        // 14 November is not settled by either: it is the next due.
        Assert.Equal("2026-11-14", (await app.Item(bill)).Str("nextDue"));
    }

    [Fact]
    public async Task Moving_the_start_date_back_settles_pattern_date_history_links_again()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-12-01", "2026-11-01");
        using var _ = app;
        var september = await app.Payment(cash, phone, "2026-09-14", 8000);
        var october = await app.Payment(cash, phone, "2026-10-14", 8000);
        await app.StoreLink(september, bill, "2026-09-14");
        await app.StoreLink(october, bill, "2026-10-14");

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { startDate = "2026-09-01" }));

        Assert.Equal("2026-09-14", await app.LinkOf(cash, september));
        Assert.Equal("2026-10-14", await app.LinkOf(cash, october));
        Assert.Equal("2026-11-14", (await app.Item(bill)).Str("nextDue"));
    }

    [Fact]
    public async Task A_payment_whose_old_occurrence_is_now_before_a_typed_start_stays_as_history()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-12-01", "2026-10-14");
        using var _ = app;
        var late = await app.Payment(cash, phone, "2026-11-25", 8000);
        Assert.Equal("2026-11-14", await app.LinkOf(cash, late));

        // Due on the 30th from 20 November, a start the owner typed: 14 November was a real occurrence and is now before
        // the start, so the payment stays as history and is never re-used for 30 November.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { startDate = "2026-11-20", schedule = OccurrenceKit.MonthlyOn(30) }));

        Assert.Equal("2026-11-14", await app.LinkOf(cash, late));
        Assert.Equal("2026-11-30", (await app.Item(bill)).Str("nextDue"));
    }

    [Fact]
    public async Task A_released_payment_that_takes_nothing_is_unlinked_or_stays_history_when_its_old_link_was_before_the_start()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-12-01", "2026-11-14");
        using var _ = app;
        var paid = await app.Payment(cash, phone, "2026-11-14", 8000);

        // Due on the 20th from 1 December: 14 November is before the start and no pattern date, the nearest date (20
        // November) is before the start and nothing is in the payment's window, so it goes back to its old link.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { startDate = "2026-12-01", schedule = OccurrenceKit.MonthlyOn(20) }));
        Assert.Equal("2026-11-14", await app.LinkOf(cash, paid));

        // An inactive bill takes no released payment, and a link on or after the start date is not history.
        var (other, otherCash, gym, gymBill) = await MonthlyAsync("2026-12-01", "2026-11-14");
        using var __ = other;
        var gymPaid = await other.Payment(otherCash, gym, "2026-11-14", 8000);
        await other.Api.Ok(other.Api.Patch($"/api/scheduled-items/{gymBill}", new { isActive = false }));
        Assert.Equal("2026-11-14", await other.LinkOf(otherCash, gymPaid));
        await MoveDay(other, gymBill, 20);
        Assert.Null(await other.LinkOf(otherCash, gymPaid));
    }

    [Fact]
    public async Task A_January_gap_cured_by_hand_stays_settled_when_the_day_moves()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-12-01", "2026-01-14");
        using var _ = app;
        for (var month = 2; month <= 11; month++)
            await app.Payment(cash, phone, $"2026-{month:00}-14", 8000);
        var cure = await app.Payment(cash, phone, "2026-12-01", 8000);
        Assert.Null(await app.LinkOf(cash, cure));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{cure}", new { scheduledItemId = bill, scheduledDate = "2026-01-14" }));
        var settledBefore = await app.SettledCount(bill);

        await MoveDay(app, bill, 15);

        Assert.Equal("2026-01-15", await app.LinkOf(cash, cure));
        Assert.Equal(settledBefore, await app.SettledCount(bill));
        // The cure is dated 1 December, so December's own figure, fixed when it began, still counts the January gap.
        Assert.Equal(16000, (await app.Month("2026-12")).Figures(phone).Cents("neededCents"));
        Assert.Equal("2026-12-15", (await app.Item(bill)).Str("nextDue"));
    }

    [Fact]
    public async Task A_bill_prepaid_by_hand_two_months_ahead_keeps_that_occurrence_settled_when_the_day_moves()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-12-01", "2026-12-14");
        using var _ = app;
        var ahead = await app.Payment(cash, phone, "2026-12-01", 8000);
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{ahead}", new { scheduledItemId = bill, scheduledDate = "2027-02-14" }));

        await MoveDay(app, bill, 15);

        Assert.Equal("2027-02-15", await app.LinkOf(cash, ahead));
        // No nearer occurrence is settled: 15 December is still the next due, and January is still owed.
        Assert.Equal("2026-12-15", (await app.Item(bill)).Str("nextDue"));
        Assert.Equal(["2026-12-15"], (await app.ComingUpFor("2026-12", bill)).Select(e => e.Str("date")));
    }

    [Fact]
    public async Task After_a_category_change_no_row_is_linked_to_a_bill_it_does_not_fit()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-12-01", "2026-09-14");
        using var _ = app;
        var rows = new List<Guid>();
        foreach (var date in new[] { "2026-09-14", "2026-10-14", "2026-11-14" }) rows.Add(await app.Payment(cash, phone, date, 8000));
        var mobile = await app.Category("Mobile");

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { categoryId = mobile }));

        foreach (var row in rows)
            Assert.Equal(JsonValueKind.Null, (await app.Api.Transaction(cash, row)).GetProperty("scheduledItemId").ValueKind);
    }

    [Fact]
    public async Task A_reconciled_payment_is_never_re_matched_and_a_refused_re_fit_leaves_the_item_and_every_link_unchanged()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-12-01", "2026-09-14");
        using var _ = app;
        var september = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-09-14", amountCents = -8000, categoryId = phone, cleared = true })).Id();
        await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = 10000000 - 8000, addBalancingTransaction = false }));
        var october = await app.Payment(cash, phone, "2026-10-14", 8000);
        var november = await app.Payment(cash, phone, "2026-11-14", 8000);

        // The reconciled September link is on an occurrence the new day removes: refused, and nothing moves.
        await TestApi.Problem(await app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = OccurrenceKit.MonthlyOn(15) }), HttpStatusCode.Conflict);
        Assert.Equal(14, (await app.Item(bill)).GetProperty("schedule").GetProperty("dayOfMonth").GetInt32());
        Assert.Equal("2026-09-14", await app.LinkOf(cash, september));
        Assert.Equal("2026-10-14", await app.LinkOf(cash, october));
        Assert.Equal("2026-11-14", await app.LinkOf(cash, november));

        // With the start moved past it, the reconciled link is history and stays exactly as it was when the day moves;
        // the others move.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { startDate = "2026-10-01" }));
        await MoveDay(app, bill, 15);
        Assert.Equal("2026-09-14", await app.LinkOf(cash, september));
        Assert.Equal("2026-10-15", await app.LinkOf(cash, october));
        Assert.Equal("2026-11-15", await app.LinkOf(cash, november));
    }

    [Fact]
    public async Task Payments_are_re_matched_in_date_order_and_no_two_take_one_occurrence()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-10-01");
        var cleaning = await app.Category("Cleaning");
        var bill = (await app.CreateScheduled(new
        {
            kind = "bill", name = "Cleaning", amountCents = 8000, categoryId = cleaning, accountId = cash, startDate = "2026-11-02",
            schedule = OccurrenceKit.EveryWeeks("2026-11-02", 1),
        })).Id();
        // Entered later-dated first, so creation order is not date order; each linked to its own Monday.
        var later = await app.Payment(cash, cleaning, "2026-11-09", 8000);
        var earlier = await app.Payment(cash, cleaning, "2026-11-02", 8000);
        await app.StoreLink(later, bill, "2026-11-09");
        await app.StoreLink(earlier, bill, "2026-11-02");

        // Fortnightly on Thursdays from 5 November: both links go. The earlier payment is matched first and takes
        // 5 November, its nearest; the later one finds it taken and takes 19 November from its window.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = OccurrenceKit.EveryWeeks("2026-11-05", 2) }));

        Assert.Equal("2026-11-05", await app.LinkOf(cash, earlier));
        Assert.Equal("2026-11-19", await app.LinkOf(cash, later));
    }

    [Fact]
    public async Task A_change_to_six_monthly_never_lets_an_old_payment_settle_a_future_occurrence()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-06-20", "2026-01-14");
        using var _ = app;
        var rows = new List<Guid>();
        for (var month = 1; month <= 6; month++) rows.Add(await app.Payment(cash, phone, $"2026-{month:00}-14", 8000));

        // 480.00 every six months, January and July.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new
        {
            amountCents = 48000, schedule = new { pattern = "monthlyOnDay", dayOfMonth = 14, everyN = 6, anchor = "2026-01-01" },
        }));

        // January stays; no other payment is near a six-monthly date, so none settles 14 July (the 14 May one used to).
        Assert.Equal("2026-01-14", await app.LinkOf(cash, rows[0]));
        for (var i = 1; i < 6; i++) Assert.Null(await app.LinkOf(cash, rows[i]));
        Assert.Equal("2026-07-14", (await app.Item(bill)).Str("nextDue"));
        Assert.Equal(48000, (await app.Month("2026-07")).Figures(phone).Cents("neededCents"));
    }

    [Fact]
    public async Task A_change_to_quarterly_does_not_let_the_march_payment_settle_april()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-03-20", "2026-01-14");
        using var _ = app;
        var rows = new List<Guid>();
        for (var month = 1; month <= 3; month++) rows.Add(await app.Payment(cash, phone, $"2026-{month:00}-14", 8000));

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new
        {
            amountCents = 24000, schedule = new { pattern = "monthlyOnDay", dayOfMonth = 14, everyN = 3, anchor = "2026-01-01" },
        }));

        Assert.Equal("2026-01-14", await app.LinkOf(cash, rows[0]));
        Assert.Null(await app.LinkOf(cash, rows[1]));
        Assert.Null(await app.LinkOf(cash, rows[2]));
        Assert.Equal("2026-04-14", (await app.Item(bill)).Str("nextDue"));
        Assert.Equal(24000, (await app.Month("2026-04")).Figures(phone).Cents("neededCents"));
    }

    [Fact]
    public async Task Moving_the_day_from_the_14th_to_the_28th_with_a_later_start_does_not_let_a_14_november_payment_settle_28_november()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-12-01", "2026-10-14");
        using var _ = app;
        var november = await app.Payment(cash, phone, "2026-11-14", 8000);

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { startDate = "2026-11-20", schedule = OccurrenceKit.MonthlyOn(28) }));

        // 28 November is 14 days after the payment: too far ahead. It goes back to its old link as history.
        Assert.Equal("2026-11-14", await app.LinkOf(cash, november));
        Assert.Equal("2026-11-28", (await app.Item(bill)).Str("nextDue"));
        Assert.Equal(16000, (await app.Month("2026-12")).Figures(phone).Cents("neededCents"));
    }

    [Fact]
    public async Task A_name_only_or_amount_only_edit_moves_no_link()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-12-01", "2026-09-14");
        using var _ = app;
        var paid = await app.Payment(cash, phone, "2026-11-14", 8000);
        // A link an older rule left on a date that is no occurrence: a re-fit would release it.
        var dangling = await app.Payment(cash, phone, "2026-10-20", 8000);
        await app.StoreLink(dangling, bill, "2026-10-20");

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { name = "Phone plan" }));
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { amountCents = 99000 }));
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { isActive = false }));
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { isActive = true }));

        Assert.Equal("2026-11-14", await app.LinkOf(cash, paid));
        Assert.Equal("2026-10-20", await app.LinkOf(cash, dangling));
    }

    [Fact]
    public async Task The_re_fit_sees_the_edited_item_not_the_matchers_cached_copy()
    {
        var (app, cash, phone, bill) = await MonthlyAsync("2026-12-01", "2026-09-14");
        using var _ = app;
        var other = await app.Payment(cash, phone, "2026-09-01", 1);

        DateOnly? linked = null;
        await app.WithDbAsync(async db =>
        {
            var matcher = new OccurrenceMatcher(db);
            // Any match loads the matcher's cache of items as they are stored: due on the 14th.
            await matcher.MatchAsync(await db.Set<Transaction>().SingleAsync(t => t.Id == other));
            var item = await db.Set<ScheduledItem>().SingleAsync(i => i.Id == bill);
            var before = ItemBefore.Of(item);
            item.DayOfMonth = 20;
            await matcher.RefitAsync(item, before);
            var row = new Transaction { AccountId = cash, Date = new DateOnly(2026, 11, 20), AmountCents = -8000, CategoryId = phone };
            db.Add(row);
            await matcher.MatchAsync(row);
            linked = row.ScheduledDate;
        });

        Assert.Equal(new DateOnly(2026, 11, 20), linked);
    }

    [Fact]
    public async Task A_transaction_write_interleaved_before_a_re_fits_save_leaves_a_double_link_counted_once_and_an_old_date_settling_nothing()
    {
        var race = new RaceBeforeSave();
        using var app = new FixedDateApp("2026-11-30", race);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-10-01");
        var cleaning = await app.Category("Cleaning");
        var bill = (await app.CreateScheduled(new
        {
            kind = "bill", name = "Cleaning", amountCents = 8000, categoryId = cleaning, accountId = cash, startDate = "2026-11-02",
            schedule = OccurrenceKit.EveryWeeks("2026-11-02", 1),
        })).Id();
        var first = await app.Payment(cash, cleaning, "2026-11-02", 8000);
        var second = await app.Payment(cash, cleaning, "2026-11-09", 8000);
        Guid racedOne = default, racedTwo = default;
        // While the re-fit to fortnightly is about to save, another request enters two payments under the weekly
        // schedule as stored: they settle 16 and 23 November.
        race.When = db => db.ChangeTracker.Entries<ScheduledItem>().Any(e => e.State == EntityState.Modified);
        race.Race = async () =>
        {
            racedOne = await app.Payment(cash, cleaning, "2026-11-16", 8000);
            racedTwo = await app.Payment(cash, cleaning, "2026-11-23", 8000);
        };

        // Fortnightly from 2 November: 2, 16 and 30 November. The 9 November payment is released and takes 16 November.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = OccurrenceKit.EveryWeeks("2026-11-02", 2) }));

        Assert.True(race.Ran);
        Assert.Equal("2026-11-02", await app.LinkOf(cash, first));
        Assert.Equal("2026-11-16", await app.LinkOf(cash, second));
        Assert.Equal("2026-11-16", await app.LinkOf(cash, racedOne));
        Assert.Equal("2026-11-23", await app.LinkOf(cash, racedTwo));
        // 16 November counts once and 23 November is no occurrence: 30 November, 14 and 28 December are still owed.
        Assert.Equal("2026-11-30", (await app.Item(bill)).Str("nextDue"));
        var december = await app.Month("2026-12");
        Assert.Equal(24000, december.Figures(cleaning).Cents("monthNeededCents"));
        Assert.Equal(["2026-11-30", "2026-12-14"], (await app.ComingUpFor("2026-12", bill)).Select(e => e.Str("date")));
        Assert.Equal(["2026-11-30", "2026-12-14", "2026-12-28"],
            (await app.Expected(cash)).EnumerateArray().Where(e => e.GetProperty("scheduledItemId").GetGuid() == bill).Select(e => e.Str("date")));
    }
}
