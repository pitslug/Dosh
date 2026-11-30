using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Budget;

namespace Budgeting.Api.Tests.Scheduled;

/// <summary>Automatic and hand matching under SPEC 4.15 (R1 to R4, R6).</summary>
public class PerOccurrenceMatchingTests
{
    [Fact]
    public async Task A_bill_payment_under_half_or_over_double_the_amount_is_not_linked_and_the_boundary_cents_are()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-10-01");
        // Each case is its own bill on its own category (a category has one bill), due 14 November.
        async Task<string?> Paid(long billCents, long paidCents)
        {
            var category = await app.Category($"Band {billCents} {paidCents}");
            await app.MonthlyBill($"Band {billCents} {paidCents}", category, billCents, 14, "2026-11-14", cash);
            return await app.LinkOf(cash, await app.Payment(cash, category, "2026-11-14", paidCents));
        }

        Assert.Null(await Paid(10000, 4999));
        Assert.Equal("2026-11-14", await Paid(10000, 5000));
        Assert.Equal("2026-11-14", await Paid(10000, 20000));
        Assert.Null(await Paid(10000, 20001));
        Assert.Null(await Paid(10001, 5000));
        Assert.Equal("2026-11-14", await Paid(10001, 5001));
    }

    [Fact]
    public async Task A_zero_amount_item_takes_any_amount()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-10-01");
        var levy = await app.Category("Levy");
        await app.MonthlyBill("Levy", levy, 0, 14, "2026-11-14", cash);

        Assert.Equal("2026-11-14", await app.LinkOf(cash, await app.Payment(cash, levy, "2026-11-14", 123456)));
    }

    [Fact]
    public async Task A_hand_link_takes_any_amount()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-10-01");
        var water = await app.Category("Water");
        var bill = await app.MonthlyBill("Water", water, 10000, 14, "2026-11-14", cash);
        var small = await app.Payment(cash, water, "2026-11-14", 500);
        Assert.Null(await app.LinkOf(cash, small));

        var linked = await app.Api.Ok(app.Api.Patch($"/api/transactions/{small}", new { scheduledItemId = bill, scheduledDate = "2026-11-14" }));

        Assert.Equal("2026-11-14", linked.Str("scheduledDate"));
    }

    [Fact]
    public async Task A_payment_with_nothing_left_in_its_window_settles_the_oldest_unpaid_occurrence()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-08-01");
        var phone = await app.Category("Phone");
        await app.MonthlyBill("Phone", phone, 8000, 14, "2026-08-14", cash);
        Assert.Equal("2026-11-14", await app.LinkOf(cash, await app.Payment(cash, phone, "2026-11-14", 8000)));

        // 20 November: nothing unsettled from 26 October to 30 November, so the oldest gap, 14 August.
        var late = await app.Payment(cash, phone, "2026-11-20", 8000);

        Assert.Equal("2026-08-14", await app.LinkOf(cash, late));
    }

    [Fact]
    public async Task The_fall_back_reaches_an_unpaid_occurrence_100_days_before_the_payment_but_not_101()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-08-01");
        async Task<Guid> BillWithAugustUnpaid(string name)
        {
            var category = await app.Category(name);
            await app.MonthlyBill(name, category, 8000, 14, "2026-08-14", cash);
            foreach (var date in new[] { "2026-09-14", "2026-10-14", "2026-11-14" })
                Assert.Equal(date, await app.LinkOf(cash, await app.Payment(cash, category, date, 8000)));
            return category;
        }
        var hundred = await BillWithAugustUnpaid("Hundred");
        var hundredAndOne = await BillWithAugustUnpaid("Hundred and one");

        // 22 November is 100 days after 14 August; 23 November is 101.
        Assert.Equal("2026-08-14", await app.LinkOf(cash, await app.Payment(cash, hundred, "2026-11-22", 8000)));
        Assert.Null(await app.LinkOf(cash, await app.Payment(cash, hundredAndOne, "2026-11-23", 8000)));
    }

    [Fact]
    public async Task An_extra_payment_with_nothing_unpaid_stays_unlinked()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-10-01");
        var gym = await app.Category("Gym");
        await app.MonthlyBill("Gym", gym, 3000, 14, "2026-11-14", cash);
        Assert.Equal("2026-11-14", await app.LinkOf(cash, await app.Payment(cash, gym, "2026-11-14", 3000)));

        Assert.Null(await app.LinkOf(cash, await app.Payment(cash, gym, "2026-11-15", 3000)));
    }

    [Fact]
    public async Task A_pay_called_Pay_does_not_match_a_PayPal_refund_but_matches_ACME_PAY_0042()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-10-01");
        await app.Pay("Pay", 100000, "2026-11-01", OccurrenceKit.MonthlyOn(15), cash);

        var refund = await app.Deposit(cash, "2026-11-15", 100000, payeeName: "PayPal", memo: "PAYPAL REFUND");
        var wages = await app.Deposit(cash, "2026-11-15", 100000, payeeName: "ACME PAY 0042");

        Assert.Null(await app.LinkOf(cash, refund));
        Assert.Equal("2026-11-15", await app.LinkOf(cash, wages));
    }

    [Fact]
    public async Task A_pay_with_no_account_matches_only_on_a_cash_account_by_hand_as_well()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-10-01");
        var card = await app.Api.CreateAccount("Visa", group: "credit", asAt: "2026-10-01");
        var pay = await app.Pay("Acme Payroll", 100000, "2026-11-01", OccurrenceKit.MonthlyOn(15));

        var onCard = (await app.Api.Ingest(card, new { importId = "card:1", date = "2026-11-15", amountCents = 100000, payeeName = "Acme Payroll" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();
        Assert.Null(await app.LinkOf(card, onCard));
        var detail = await TestApi.Problem(
            await app.Api.Patch($"/api/transactions/{onCard}", new { scheduledItemId = pay, scheduledDate = "2026-11-15" }), HttpStatusCode.BadRequest);
        Assert.Contains("on a cash account", detail);

        var onCash = (await app.Api.Ingest(cash, new { importId = "cash:1", date = "2026-11-15", amountCents = 100000, payeeName = "Acme Payroll" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();
        Assert.Equal("2026-11-15", await app.LinkOf(cash, onCash));
    }

    [Fact]
    public async Task Of_two_pays_that_fit_the_closer_amount_wins_then_the_nearer_occurrence_then_the_later_then_the_lower_id()
    {
        using var app = new FixedDateApp("2026-11-30");

        // Closer amount: 1,150.00 is 50.00 from 1,200.00 and 150.00 from 1,000.00.
        var first = await app.Api.CreateAccount("Amount Cash", asAt: "2026-10-01");
        await app.Pay("Acme", 100000, "2026-11-01", OccurrenceKit.MonthlyOn(15), first);
        var larger = await app.Pay("Acme Pay", 120000, "2026-11-01", OccurrenceKit.MonthlyOn(15), first);
        var byAmount = await app.Deposit(first, "2026-11-15", 115000, memo: "ACME PAY");
        Assert.Equal(larger, (await app.Api.Transaction(first, byAmount)).GetProperty("scheduledItemId").GetGuid());

        // Same amount: the 20th is 2 days from 18 November, the 10th is 8.
        var second = await app.Api.CreateAccount("Nearer Cash", asAt: "2026-10-01");
        await app.Pay("Acme", 100000, "2026-11-01", OccurrenceKit.MonthlyOn(10), second);
        var twentieth = await app.Pay("Acme", 100000, "2026-11-01", OccurrenceKit.MonthlyOn(20), second);
        var byNearness = await app.Deposit(second, "2026-11-18", 100000, memo: "ACME");
        Assert.Equal(twentieth, (await app.Api.Transaction(second, byNearness)).GetProperty("scheduledItemId").GetGuid());

        // Same amount and distance (5 days each way): the later occurrence.
        var third = await app.Api.CreateAccount("Later Cash", asAt: "2026-10-01");
        await app.Pay("Acme", 100000, "2026-11-01", OccurrenceKit.MonthlyOn(10), third);
        var later = await app.Pay("Acme", 100000, "2026-11-01", OccurrenceKit.MonthlyOn(20), third);
        var byLater = await app.Deposit(third, "2026-11-15", 100000, memo: "ACME");
        Assert.Equal(later, (await app.Api.Transaction(third, byLater)).GetProperty("scheduledItemId").GetGuid());
        Assert.Equal("2026-11-20", await app.LinkOf(third, byLater));

        // Everything equal: the lower item id, whichever was created first. Pairs are made until both orders occur.
        bool lowerFirst = false, higherFirst = false;
        for (var n = 0; n < 40 && !(lowerFirst && higherFirst); n++)
        {
            var account = await app.Api.CreateAccount($"Id Cash {n}", asAt: "2026-10-01");
            var one = await app.Pay("Acme", 100000, "2026-11-01", OccurrenceKit.MonthlyOn(15), account);
            var two = await app.Pay("Acme", 100000, "2026-11-01", OccurrenceKit.MonthlyOn(15), account);
            if (one.CompareTo(two) < 0 ? lowerFirst : higherFirst) continue;
            if (one.CompareTo(two) < 0) lowerFirst = true; else higherFirst = true;
            var byId = await app.Deposit(account, "2026-11-15", 100000, memo: "ACME");
            Assert.Equal(one.CompareTo(two) < 0 ? one : two, (await app.Api.Transaction(account, byId)).GetProperty("scheduledItemId").GetGuid());
        }
        Assert.True(lowerFirst && higherFirst);
    }

    [Fact]
    public async Task A_deposit_exactly_halfway_between_two_unsettled_occurrences_takes_the_later()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-10-01");
        await app.Pay("Acme Payroll", 200000, "2026-11-02", OccurrenceKit.EveryWeeks("2026-11-02", 2), cash);

        // 9 November is 7 days after 2 November and 7 days before 16 November.
        var deposit = await app.Deposit(cash, "2026-11-09", 200000, payeeName: "Acme Payroll");

        Assert.Equal("2026-11-16", await app.LinkOf(cash, deposit));
    }

    [Fact]
    public async Task A_pay_matches_through_any_name_its_payee_answers_to()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-10-01");
        var spending = await app.Api.Spending();
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-10-02", amountCents = -100, payeeName = "Acme Payroll Services", categoryId = spending });
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-10-02", amountCents = -100, payeeName = "Northwind Holdings", categoryId = spending });
        var payees = (await app.Api.Get("/api/payees?query=")).EnumerateArray().ToDictionary(p => p.Str("name")!, p => p.Id());
        await app.Api.Ok(app.Api.Post($"/api/payees/{payees["Acme Payroll Services"]}/merge", new { intoId = payees["Northwind Holdings"] }));
        await app.Pay("Acme Payroll", 300000, "2026-11-01", OccurrenceKit.MonthlyOn(15), cash);

        // The payee shown is Northwind Holdings; it also answers to Acme Payroll Services.
        var deposit = await app.Deposit(cash, "2026-11-15", 300000, payeeName: "Northwind Holdings");

        Assert.Equal("2026-11-15", await app.LinkOf(cash, deposit));
    }

    [Fact]
    public async Task A_deposit_above_double_stays_unlinked_and_the_next_takes_its_own_occurrence_not_the_missed_one()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-10-01");
        var pay = await app.Pay("Acme Payroll", 100000, "2026-11-02", OccurrenceKit.EveryWeeks("2026-11-02", 2), cash);

        var bonus = await app.Deposit(cash, "2026-11-16", 200001, payeeName: "Acme Payroll");
        var next = await app.Deposit(cash, "2026-11-30", 100000, payeeName: "Acme Payroll");

        Assert.Null(await app.LinkOf(cash, bonus));
        Assert.Equal("2026-11-30", await app.LinkOf(cash, next));
        // 30 November has landed: nothing shows it as still to come. 14 December is next.
        var month = await app.Month("2026-11");
        Assert.Equal("2026-12-14", month.GetProperty("pays").EnumerateArray().Single(p => p.GetProperty("scheduledItemId").GetGuid() == pay).Str("nextDate"));
        Assert.Equal(["2026-12-14"], (await app.ComingUpFor("2026-11", pay)).Select(e => e.Str("date")));
        Assert.DoesNotContain("2026-11-30", (await app.Expected(cash)).EnumerateArray().Select(e => e.Str("date")));
        Assert.Equal("2026-12-14", (await app.Item(pay)).Str("nextDue"));
    }

    [Fact]
    public async Task A_link_to_a_date_that_is_not_an_occurrence_on_or_after_the_start_settles_nothing_in_any_figure()
    {
        using var app = new FixedDateApp("2026-12-01");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-10-01");
        var rates = await app.Category("Rates");
        var bill = await app.MonthlyBill("Rates", rates, 8000, 14, "2026-12-14", cash);
        // One link before the start date (history), one to a date the bill is never due.
        var early = await app.Payment(cash, rates, "2026-11-14", 8000);
        var odd = await app.Payment(cash, rates, "2026-11-28", 8000);
        await app.StoreLink(early, bill, "2026-11-14");
        await app.StoreLink(odd, bill, "2026-12-15");

        var december = await app.Month("2026-12");
        var category = december.CategoryIn(rates);
        Assert.Equal(8000, category.GetProperty("figures").Cents("neededCents"));
        Assert.Equal("2026-12-14", category.Str("dueDate"));
        Assert.Equal("2026-12-14", category.GetProperty("bill").Str("nextDue"));
        Assert.Equal(JsonValueKind.Null, category.GetProperty("bill").GetProperty("paidThrough").ValueKind);
        Assert.Equal(["2026-12-14"], (await app.ComingUpFor("2026-12", bill)).Select(e => e.Str("date")));
        Assert.Contains("2026-12-14", (await app.Expected(cash)).EnumerateArray().Select(e => e.Str("date")));
        var runway = await app.Api.Get("/api/budget/2026-12/runway?scale=month");
        Assert.Equal(8000, runway.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("categoryId").GetGuid() == rates)
            .GetProperty("cells")[0].Cents("neededCents"));
    }
}
