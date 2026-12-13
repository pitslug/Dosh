using System.Data.Common;
using System.Net;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Valuations;
using Budgeting.Engine;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Budgeting.Api.Tests.Valuations;

/// <summary>
/// A tracking account's history (docs/SPEC.md 4.29): the read with its 12-month change and growth a year, edits in place, and
/// one valuation a day. Every test has its own database and a fixed today, 13 December 2026. All figures are invented.
/// </summary>
public class ValuationHistoryTests
{
    private const string Today = "2026-12-13";

    private static DateOnly D(string date) => DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture);

    private static Task<Guid> House(TestApi api, string asAt = "2018-05-14", long opening = 61_000_000) =>
        api.CreateAccount("History House", group: "tracking", trackingKind: "property", openingCents: opening, asAt: asAt);

    private static Task<JsonElement> Add(TestApi api, Guid account, string date, long cents) =>
        api.Ok(api.Post($"/api/accounts/{account}/valuations", new { date, amountCents = cents }));

    private static async Task<string> Refused(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        var detail = await TestApi.Problem(response, status);
        if (code is not null)
        {
            var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal(code, body.GetProperty("code").GetString());
        }
        return detail;
    }

    [Fact]
    public async Task The_read_gives_the_value_the_change_in_12_months_growth_a_year_and_each_rows_change_and_growth()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api);
        await Add(app.Api, house, "2025-12-01", 72_000_000);
        await Add(app.Api, house, "2026-09-30", 78_000_000);

        var read = await app.Api.Get($"/api/accounts/{house}/valuations");

        Assert.Equal(78_000_000, read.Cents("valueCents"));
        Assert.Equal("2026-09-30", read.Str("latestDate"));
        // A year before today is 13 December 2025; the value then was the valuation of 1 December 2025.
        Assert.Equal("2025-12-13", read.GetProperty("yearAgo").Str("date"));
        Assert.Equal(72_000_000, read.GetProperty("yearAgo").Cents("valueCents"));
        Assert.Equal(6_000_000, read.Cents("yearChangeCents"));
        Assert.Equal(298, read.GetProperty("growthBp").GetInt32());
        Assert.Equal("2018-05-14", read.Str("growthSince"));

        var rows = read.GetProperty("valuations").EnumerateArray().ToList();
        Assert.Equal(["2026-09-30", "2025-12-01", "2018-05-14"], rows.Select(r => r.Str("date")));
        Assert.Equal([78_000_000L, 72_000_000L, 61_000_000L], rows.Select(r => r.Cents("amountCents")));
        Assert.Equal(6_000_000, rows[0].Cents("changeCents"));
        Assert.Equal(Growth.AnnualRateBp(72_000_000, 78_000_000, D("2025-12-01"), D("2026-09-30")), rows[0].GetProperty("growthBp").GetInt32());
        Assert.Equal(11_000_000, rows[1].Cents("changeCents"));
        Assert.Equal(Growth.AnnualRateBp(61_000_000, 72_000_000, D("2018-05-14"), D("2025-12-01")), rows[1].GetProperty("growthBp").GetInt32());
        Assert.Equal(JsonValueKind.Null, rows[2].GetProperty("changeCents").ValueKind);
        Assert.Equal(JsonValueKind.Null, rows[2].GetProperty("growthBp").ValueKind);
        Assert.All(rows, r => Assert.NotEqual(Guid.Empty, r.Id()));
    }

    [Fact]
    public async Task One_valuation_has_no_growth_and_nothing_a_year_ago_when_it_is_younger()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api, asAt: "2026-06-01", opening: 50_000_000);

        var read = await app.Api.Get($"/api/accounts/{house}/valuations");

        Assert.Equal(50_000_000, read.Cents("valueCents"));
        Assert.Equal("2026-06-01", read.Str("latestDate"));
        Assert.Equal(JsonValueKind.Null, read.GetProperty("yearAgo").ValueKind);
        Assert.Equal(JsonValueKind.Null, read.GetProperty("yearChangeCents").ValueKind);
        Assert.Equal(JsonValueKind.Null, read.GetProperty("growthBp").ValueKind);
        Assert.Equal(JsonValueKind.Null, read.GetProperty("growthSince").ValueKind);
        var only = Assert.Single(read.GetProperty("valuations").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, only.GetProperty("changeCents").ValueKind);
    }

    [Fact]
    public async Task With_no_valuation_a_year_ago_the_change_is_null_but_growth_is_read_from_the_first()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api, asAt: "2026-01-10", opening: 50_000_000);
        await Add(app.Api, house, "2026-11-10", 52_000_000);

        var read = await app.Api.Get($"/api/accounts/{house}/valuations");

        Assert.Equal(JsonValueKind.Null, read.GetProperty("yearAgo").ValueKind);
        Assert.Equal(JsonValueKind.Null, read.GetProperty("yearChangeCents").ValueKind);
        Assert.Equal(Growth.AnnualRateBp(50_000_000, 52_000_000, D("2026-01-10"), D("2026-11-10")), read.GetProperty("growthBp").GetInt32());
        Assert.Equal("2026-01-10", read.Str("growthSince"));
    }

    [Fact]
    public async Task A_year_before_29_February_is_28_February()
    {
        using var app = new FixedDateApp("2028-02-29");
        var house = await House(app.Api, asAt: "2027-02-28", opening: 50_000_000);
        await Add(app.Api, house, "2027-03-01", 51_000_000);

        var read = await app.Api.Get($"/api/accounts/{house}/valuations");

        Assert.Equal("2027-02-28", read.GetProperty("yearAgo").Str("date"));
        Assert.Equal(50_000_000, read.GetProperty("yearAgo").Cents("valueCents"));
        Assert.Equal(1_000_000, read.Cents("yearChangeCents"));
    }

    [Fact]
    public async Task Only_valuations_dated_after_today_read_as_no_value_and_no_latest_date()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api, asAt: "2026-06-01", opening: 50_000_000);
        // No write makes this since 13 December 2026, but data stored before then may hold it: moved directly in the database.
        await app.WithDbAsync(async db =>
        {
            var v = await db.Set<Valuation>().SingleAsync(x => x.AccountId == house);
            v.Date = D("2027-01-05");
            await db.SaveChangesAsync();
        });

        var read = await app.Api.Get($"/api/accounts/{house}/valuations");

        Assert.Equal(0, read.Cents("valueCents"));
        Assert.Equal(JsonValueKind.Null, read.GetProperty("latestDate").ValueKind);
        Assert.Equal(JsonValueKind.Null, read.GetProperty("growthBp").ValueKind);
        Assert.Single(read.GetProperty("valuations").EnumerateArray());
    }

    [Fact]
    public async Task A_valuation_is_edited_in_place_and_fields_left_out_stay_as_stored()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api, asAt: "2026-01-10", opening: 50_000_000);
        var later = await Add(app.Api, house, "2026-11-10", 52_000_000);

        var moved = await app.Api.Ok(app.Api.Patch($"/api/valuations/{later.Id()}", new { date = "2026-11-20" }));
        Assert.Equal("2026-11-20", moved.Str("date"));
        Assert.Equal(52_000_000, moved.Cents("amountCents"));

        var revalued = await app.Api.Ok(app.Api.Patch($"/api/valuations/{later.Id()}", new { amountCents = 53_500_000 }));
        Assert.Equal("2026-11-20", revalued.Str("date"));
        Assert.Equal(53_500_000, revalued.Cents("amountCents"));

        var read = await app.Api.Get($"/api/accounts/{house}/valuations");
        Assert.Equal(53_500_000, read.Cents("valueCents"));
        Assert.Equal("2026-11-20", read.Str("latestDate"));
        Assert.Equal(53_500_000, (await app.Api.Account(house)).Cents("balanceCents"));
    }

    [Fact]
    public async Task An_unknown_valuation_is_not_found()
    {
        using var app = new FixedDateApp(Today);
        await Refused(await app.Api.Patch($"/api/valuations/{Guid.NewGuid()}", new { amountCents = 1 }), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_value_below_nothing_is_refused_on_add_and_edit()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api, asAt: "2026-01-10", opening: 50_000_000);
        var first = (await app.Api.Get($"/api/accounts/{house}/valuations")).GetProperty("valuations")[0].Id();

        Assert.Equal("A value cannot be below $0.00.", await Refused(
            await app.Api.Post($"/api/accounts/{house}/valuations", new { date = "2026-11-10", amountCents = -1 }), HttpStatusCode.BadRequest, "valuation_below_zero"));
        Assert.Equal("A value cannot be below $0.00.", await Refused(
            await app.Api.Patch($"/api/valuations/{first}", new { amountCents = -1 }), HttpStatusCode.BadRequest, "valuation_below_zero"));

        // Nothing is the lowest value allowed.
        Assert.Equal(0, (await app.Api.Ok(app.Api.Patch($"/api/valuations/{first}", new { amountCents = 0 }))).Cents("amountCents"));
    }

    [Fact]
    public async Task A_value_beyond_the_largest_amount_is_refused_on_edit()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api, asAt: "2026-01-10", opening: 50_000_000);
        var first = (await app.Api.Get($"/api/accounts/{house}/valuations")).GetProperty("valuations")[0].Id();

        Assert.Equal($"The value {Budgeting.Api.Infrastructure.AmountBounds.BeyondWords}", await Refused(
            await app.Api.Patch($"/api/valuations/{first}", new { amountCents = Budgeting.Api.Import.ImportPlanner.MaxCents + 1 }), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task A_valuation_dated_after_today_is_refused_on_add_and_edit()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api, asAt: "2026-01-10", opening: 50_000_000);
        var first = (await app.Api.Get($"/api/accounts/{house}/valuations")).GetProperty("valuations")[0].Id();

        Assert.Equal("A valuation cannot be dated after today.", await Refused(
            await app.Api.Post($"/api/accounts/{house}/valuations", new { date = "2026-12-14", amountCents = 1 }), HttpStatusCode.BadRequest, "valuation_date_after_today"));
        Assert.Equal("A valuation cannot be dated after today.", await Refused(
            await app.Api.Patch($"/api/valuations/{first}", new { date = "2026-12-14" }), HttpStatusCode.BadRequest, "valuation_date_after_today"));

        // Today itself is allowed.
        Assert.Equal(Today, (await Add(app.Api, house, Today, 51_000_000)).Str("date"));
    }

    [Fact]
    public async Task A_valuation_dated_outside_the_dates_the_app_holds_is_refused_on_add_and_edit()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api, asAt: "2026-01-10", opening: 50_000_000);
        var first = (await app.Api.Get($"/api/accounts/{house}/valuations")).GetProperty("valuations")[0].Id();

        await Refused(await app.Api.Post($"/api/accounts/{house}/valuations", new { date = "1899-12-31", amountCents = 1 }), HttpStatusCode.BadRequest);
        await Refused(await app.Api.Patch($"/api/valuations/{first}", new { date = "1899-12-31" }), HttpStatusCode.BadRequest);
        Assert.Single((await app.Api.Get($"/api/accounts/{house}/valuations")).GetProperty("valuations").EnumerateArray());
    }

    [Fact]
    public async Task An_add_on_a_date_that_has_a_valuation_is_refused_with_the_date_in_words()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api, asAt: "2026-01-10", opening: 50_000_000);
        await Add(app.Api, house, "2026-03-31", 51_000_000);

        Assert.Equal("There is already a valuation on 31 Mar 2026. Edit that one instead.", await Refused(
            await app.Api.Post($"/api/accounts/{house}/valuations", new { date = "2026-03-31", amountCents = 52_000_000 }),
            HttpStatusCode.Conflict, ValuationService.DateTakenCode));
        Assert.Equal(2, (await app.Api.Get($"/api/accounts/{house}/valuations")).GetProperty("valuations").GetArrayLength());
    }

    [Fact]
    public async Task An_edit_moving_a_valuation_onto_a_date_that_has_another_is_refused()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api, asAt: "2026-01-10", opening: 50_000_000);
        var later = await Add(app.Api, house, "2026-09-30", 51_000_000);

        Assert.Equal("There is already a valuation on 10 Jan 2026. Edit that one instead.", await Refused(
            await app.Api.Patch($"/api/valuations/{later.Id()}", new { date = "2026-01-10" }),
            HttpStatusCode.Conflict, ValuationService.DateTakenCode));
        Assert.Equal("2026-09-30", (await app.Api.Get($"/api/accounts/{house}/valuations")).Str("latestDate"));
    }

    [Fact]
    public async Task An_edit_keeping_its_own_date_is_allowed_even_beside_a_stored_twin()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api, asAt: "2026-01-10", opening: 50_000_000);
        var twin = Guid.NewGuid();
        // Two valuations on one day, as data stored before the rule may hold.
        await app.WithDbAsync(async db =>
        {
            db.Add(new Valuation { Id = twin, AccountId = house, Date = D("2026-01-10"), AmountCents = 50_500_000 });
            await db.SaveChangesAsync();
        });

        Assert.Equal(49_000_000, (await app.Api.Ok(app.Api.Patch($"/api/valuations/{twin}", new { amountCents = 49_000_000 }))).Cents("amountCents"));
        Assert.Equal(48_000_000, (await app.Api.Ok(app.Api.Patch($"/api/valuations/{twin}", new { date = "2026-01-10", amountCents = 48_000_000 }))).Cents("amountCents"));
    }

    [Fact]
    public async Task Growth_and_its_since_date_are_null_when_nothing_older_than_the_latest_counts()
    {
        using var app = new FixedDateApp(Today);
        // One valuation on or before today, and one after it (stored before the rule).
        var house = await House(app.Api, asAt: "2026-06-01", opening: 50_000_000);
        await app.WithDbAsync(async db =>
        {
            db.Add(new Valuation { AccountId = house, Date = D("2027-01-05"), AmountCents = 55_000_000 });
            await db.SaveChangesAsync();
        });

        var read = await app.Api.Get($"/api/accounts/{house}/valuations");

        Assert.Equal("2026-06-01", read.Str("latestDate"));
        Assert.Equal(JsonValueKind.Null, read.GetProperty("growthBp").ValueKind);
        Assert.Equal(JsonValueKind.Null, read.GetProperty("growthSince").ValueKind);
    }

    [Fact]
    public async Task Growth_and_its_since_date_are_null_with_same_day_twins_only()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api, asAt: "2026-06-01", opening: 50_000_000);
        await app.WithDbAsync(async db =>
        {
            db.Add(new Valuation { AccountId = house, Date = D("2026-06-01"), AmountCents = 51_000_000 });
            await db.SaveChangesAsync();
        });

        var read = await app.Api.Get($"/api/accounts/{house}/valuations");

        Assert.Equal(JsonValueKind.Null, read.GetProperty("growthBp").ValueKind);
        Assert.Equal(JsonValueKind.Null, read.GetProperty("growthSince").ValueKind);
    }

    [Fact]
    public async Task Same_day_twins_are_listed_greater_id_first_and_the_greater_id_is_the_value()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api, asAt: "2026-01-10", opening: 50_000_000);
        var low = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var high = Guid.Parse("ffffffff-ffff-ffff-ffff-fffffffffff1");
        await app.WithDbAsync(async db =>
        {
            db.Add(new Valuation { Id = high, AccountId = house, Date = D("2026-11-20"), AmountCents = 53_000_000 });
            db.Add(new Valuation { Id = low, AccountId = house, Date = D("2026-11-20"), AmountCents = 52_000_000 });
            await db.SaveChangesAsync();
        });

        var read = await app.Api.Get($"/api/accounts/{house}/valuations");

        var rows = read.GetProperty("valuations").EnumerateArray().ToList();
        Assert.Equal([high, low], rows.Take(2).Select(r => r.Id()));
        Assert.Equal(53_000_000, read.Cents("valueCents"));
        // The greater id's row reads its change from its twin.
        Assert.Equal(1_000_000, rows[0].Cents("changeCents"));
        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("growthBp").ValueKind);
    }

    [Fact]
    public async Task A_patch_emptying_the_date_or_the_value_is_refused()
    {
        using var app = new FixedDateApp(Today);
        var house = await House(app.Api, asAt: "2026-01-10", opening: 50_000_000);
        var first = (await app.Api.Get($"/api/accounts/{house}/valuations")).GetProperty("valuations")[0].Id();

        await Refused(await app.Api.Send(HttpMethod.Patch, $"/api/valuations/{first}", """{"date":null}"""), HttpStatusCode.BadRequest);
        await Refused(await app.Api.Send(HttpMethod.Patch, $"/api/valuations/{first}", """{"amountCents":null}"""), HttpStatusCode.BadRequest);

        var only = Assert.Single((await app.Api.Get($"/api/accounts/{house}/valuations")).GetProperty("valuations").EnumerateArray());
        Assert.Equal(("2026-01-10", 50_000_000L), (only.Str("date"), only.Cents("amountCents")));
    }

    [Fact]
    public async Task Another_budgets_valuation_answers_an_edit_exactly_as_one_that_does_not_exist()
    {
        using var app = new FixedDateApp(Today);
        var other = app.Api.ForBudget(await Budgets.BudgetKit.CreateBudgetAsync(app.Api.Client, "Valuations elsewhere"));
        var theirs = await House(other, asAt: "2026-01-10", opening: 50_000_000);
        var theirValuation = (await other.Get($"/api/accounts/{theirs}/valuations")).GetProperty("valuations")[0].Id();

        var foreign = await app.Api.Patch($"/api/valuations/{theirValuation}", new { amountCents = 1 });
        var unknown = await app.Api.Patch($"/api/valuations/{Guid.NewGuid()}", new { amountCents = 1 });

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(await Budgets.BudgetKit.RefusalAsync(unknown), await Budgets.BudgetKit.RefusalAsync(foreign));
        Assert.Equal(50_000_000, (await other.Get($"/api/accounts/{theirs}/valuations")).Cents("valueCents"));
    }

    [Fact]
    public async Task A_new_tracking_account_s_first_valuation_follows_the_same_rules()
    {
        using var app = new FixedDateApp(Today);

        Assert.Equal("A valuation cannot be dated after today.", await Refused(await app.Api.Post("/api/accounts",
            new { name = "Future house", group = "tracking", trackingKind = "property", openingCents = 1, asAt = "2026-12-14" }), HttpStatusCode.BadRequest, "valuation_date_after_today"));
        Assert.Equal("A value cannot be below $0.00.", await Refused(await app.Api.Post("/api/accounts",
            new { name = "Negative house", group = "tracking", trackingKind = "property", openingCents = -1, asAt = "2026-12-01" }), HttpStatusCode.BadRequest, "valuation_below_zero"));
        Assert.DoesNotContain("house", (await app.Api.Get("/api/accounts")).GetRawText());

        // Today and nothing are allowed.
        await app.Api.Ok(app.Api.Post("/api/accounts",
            new { name = "Empty block", group = "tracking", trackingKind = "property", openingCents = 0, asAt = Today }));
    }

    /// <summary>Records the isolation level of every database transaction the app begins.</summary>
    private sealed class TransactionLevels : DbTransactionInterceptor
    {
        public List<System.Data.IsolationLevel> Seen { get; } = [];

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            lock (Seen) Seen.Add(eventData.IsolationLevel);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Adds_and_edits_check_and_write_in_a_serialisable_transaction()
    {
        var levels = new TransactionLevels();
        using var app = new FixedDateApp(Today, levels);
        var house = await House(app.Api, asAt: "2026-01-10", opening: 50_000_000);

        lock (levels.Seen) levels.Seen.Clear();
        var added = await Add(app.Api, house, "2026-11-10", 51_000_000);
        lock (levels.Seen) Assert.Equal([System.Data.IsolationLevel.Serializable], levels.Seen);

        lock (levels.Seen) levels.Seen.Clear();
        await app.Api.Ok(app.Api.Patch($"/api/valuations/{added.Id()}", new { date = "2026-11-11" }));
        lock (levels.Seen) Assert.Equal([System.Data.IsolationLevel.Serializable], levels.Seen);
    }

    private sealed class FakeDbException(string state) : DbException("refused")
    {
        public override string SqlState => state;
    }

    /// <summary>Fails the next <see cref="Clashes"/> saves of a valuation with a serialisation clash.</summary>
    private sealed class ClashingSaves : SaveChangesInterceptor
    {
        public int Clashes;
        public int Saves;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<Valuation>().Any(e => e.State is EntityState.Added or EntityState.Modified))
            {
                Saves++;
                if (Clashes > 0)
                {
                    Clashes--;
                    throw new DbUpdateException("saving failed", new FakeDbException("40001"));
                }
            }
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task A_serialisation_clash_is_tried_once_more()
    {
        var clashes = new ClashingSaves();
        using var app = new FixedDateApp(Today, clashes);
        var house = await House(app.Api, asAt: "2026-01-10", opening: 50_000_000);

        clashes.Clashes = 1;
        clashes.Saves = 0;
        Assert.Equal(51_000_000, (await Add(app.Api, house, "2026-11-10", 51_000_000)).Cents("amountCents"));
        Assert.Equal(2, clashes.Saves);
        Assert.Equal(2, (await app.Api.Get($"/api/accounts/{house}/valuations")).GetProperty("valuations").GetArrayLength());
    }

    [Fact]
    public async Task A_second_serialisation_clash_answers_that_the_date_is_taken()
    {
        var clashes = new ClashingSaves();
        using var app = new FixedDateApp(Today, clashes);
        var house = await House(app.Api, asAt: "2026-01-10", opening: 50_000_000);
        var first = (await app.Api.Get($"/api/accounts/{house}/valuations")).GetProperty("valuations")[0].Id();

        clashes.Clashes = 2;
        Assert.Equal("There is already a valuation on 10 Nov 2026. Edit that one instead.", await Refused(
            await app.Api.Post($"/api/accounts/{house}/valuations", new { date = "2026-11-10", amountCents = 51_000_000 }),
            HttpStatusCode.Conflict, ValuationService.DateTakenCode));

        clashes.Clashes = 2;
        Assert.Equal("There is already a valuation on 9 Jan 2026. Edit that one instead.", await Refused(
            await app.Api.Patch($"/api/valuations/{first}", new { date = "2026-01-09" }),
            HttpStatusCode.Conflict, ValuationService.DateTakenCode));
        Assert.Single((await app.Api.Get($"/api/accounts/{house}/valuations")).GetProperty("valuations").EnumerateArray());
    }
}
