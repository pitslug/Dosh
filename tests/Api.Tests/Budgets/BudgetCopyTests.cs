using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Assistant;
using Budgeting.Api.Budgets;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Budget;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using BudgetRow = Budgeting.Api.Budgets.Budget;
using NeedRow = Budgeting.Api.Categories.Need;

namespace Budgeting.Api.Tests.Budgets;

/// <summary>
/// A new budget from another (docs/SPEC.md 4.43): what comes with the categories tick and with the payees tick, what never
/// comes, the refusals, the one save, the reader's snapshot and its fixed number of queries. All names and figures are invented.
/// </summary>
public class BudgetCopyTests
{
    private const string Today = "2026-12-21";

    private static Task<HttpResponseMessage> Create(HttpClient client, string name, Guid? from, bool categories, bool payees) =>
        client.PostAsJsonAsync("/api/budgets", new { name, from = new { budgetId = from, categories, payees } });

    private static async Task<JsonElement> CreatedAsync(HttpClient client, string name, Guid from, bool categories = true, bool payees = true)
    {
        var response = await Create(client, name, from, categories, payees);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string Counts(JsonElement created)
    {
        var c = created.GetProperty("copied");
        return string.Join(" ", new[] { "groups", "categories", "needs", "pays", "payees", "rules", "leftOut" }.Select(k => $"{k}={c.GetProperty(k).GetInt32()}"));
    }

    /// <summary>The source's rows, written straight to the database so stored shapes the API would refuse can be had.</summary>
    private sealed class Source
    {
        public Guid Id;
        public Guid Visa, Loan, CornerShop, Food, Car, Holiday;
    }

    private static Category Cat(Guid group, string name, int order, Guid? parent = null) =>
        new() { GroupId = group, ParentId = parent, Name = name, SortOrder = order };

    private static ScheduledItem Bill(Guid category, string name, long cents, SchedulePatternKind pattern, string start) =>
        new() { Kind = ScheduledKind.Bill, Name = name, AmountCents = cents, CategoryId = category, Pattern = pattern, StartDate = DateOnly.Parse(start) };

    private static async Task<Source> SeedAsync(FixedDateApp app)
    {
        var s = new Source { Id = await BudgetKit.CreateBudgetAsync(app.Api.Client, "Source") };
        var api = app.Api.ForBudget(s.Id);
        await api.Ok(api.Put("/api/settings", new { weekCountWeekday = "tuesday" }));
        var everyday = await api.CreateAccount("Everyday", openingCents: 250_000);
        s.Visa = await api.CreateAccount("Visa", group: "credit");
        s.Loan = await api.CreateAccount("Car loan", group: "loan", openingCents: -1_800_000,
            loan: new { rateBasisPoints = 615, repaymentCents = 45_000, frequency = "monthly", nextDue = "2027-01-08" });
        var shopping = await api.NewCategory("Shopping");
        await api.CreateTransaction(new { accountId = everyday, date = "2026-12-02", amountCents = -4_200, categoryId = shopping });
        await api.Ok(api.Put($"/api/budget/2026-12/categories/{shopping}", new { allocatedCents = 10_000 }));

        await app.WithDbAsync(async db =>
        {
            var cardGroup = await db.Set<CategoryGroup>().SingleAsync(g => g.SystemKind == PaymentGroupKind.CardPayments);
            var living = new CategoryGroup { Name = "Living", SortOrder = 2, ExternalId = "ext-living" };
            var empty = new CategoryGroup { Name = "Empty", SortOrder = 5 };
            db.AddRange(living, empty);

            var food = Cat(living.Id, "Food", 1);
            food.Priority = CategoryPriority.Critical;
            food.ExternalId = "ext-food";
            var rent = Cat(living.Id, "Rent", 2);
            var car = Cat(living.Id, "Car", 3);
            var rego = Cat(living.Id, "Rego", 1, car.Id);
            var tyres = Cat(living.Id, "Tyres", 2, car.Id);
            tyres.IsHidden = true;
            tyres.Priority = CategoryPriority.Flexible;
            var kids = Cat(living.Id, "Kids", 4);
            var shoes = Cat(living.Id, "Shoes", 1, kids.Id);
            var buffer = Cat(living.Id, "Buffer", 5);
            buffer.IsMonthlyBuffer = true;
            var holiday = Cat(living.Id, "Holiday", 6);
            var concert = Cat(living.Id, "Concert", 7);
            var gym = Cat(living.Id, "Gym", 8);
            var phone = Cat(living.Id, "Phone", 9);
            var water = Cat(living.Id, "Water", 10);
            var council = Cat(living.Id, "Council", 11);
            var insurance = Cat(living.Id, "Insurance", 12);
            var broken = Cat(living.Id, "Broken", 13);
            var odd = Cat(living.Id, "Odd", 14);
            var big = Cat(living.Id, "Big", 15);
            var fees = Cat(cardGroup.Id, "Fees", 9);
            db.AddRange(food, rent, car, rego, tyres, kids, shoes, buffer, holiday, concert, gym, phone, water, council, insurance, broken, odd, big, fees);
            db.Add(new CategoryAlias { CategoryId = food.Id, ExternalId = "ext-merged" });

            db.AddRange(
                new NeedRow { CategoryId = food.Id, Kind = NeedKind.Weekly, AmountCents = 15_000 },
                new NeedRow { CategoryId = tyres.Id, Kind = NeedKind.Monthly, AmountCents = 5_000, Mode = NeedMode.SetAside },
                new NeedRow { CategoryId = gym.Id, Kind = NeedKind.Fortnightly, AmountCents = 3_000 },
                new NeedRow { CategoryId = phone.Id, Kind = NeedKind.Monthly, AmountCents = 6_500 },
                // Left out: a parent's need, the buffer's own, an unreadable row, an amount beyond the bound.
                new NeedRow { CategoryId = kids.Id, Kind = NeedKind.Monthly, AmountCents = 1_000 },
                new NeedRow { CategoryId = buffer.Id, Kind = NeedKind.Monthly, AmountCents = 1_000 },
                new NeedRow { CategoryId = broken.Id, Kind = NeedKind.Bill, AmountCents = 1_000 },
                new NeedRow { CategoryId = big.Id, Kind = NeedKind.Monthly, AmountCents = Budgeting.Api.Import.ImportPlanner.MaxCents + 1 });

            var rentBill = Bill(rent.Id, "Rent", 180_000, SchedulePatternKind.MonthlyOnDay, "2026-11-01");
            rentBill.Anchor = new DateOnly(2026, 11, 1);
            rentBill.EveryN = 1;
            rentBill.DayOfMonth = 20;
            rentBill.OffsetDays = -2;
            rentBill.WeekendRule = WeekendRule.PreviousWeekday;
            rentBill.Mode = NeedMode.SetAside;
            var regoBill = Bill(rego.Id, "Rego", 80_000, SchedulePatternKind.EveryNWeeks, "2026-12-04");
            regoBill.Anchor = new DateOnly(2026, 12, 4);
            regoBill.EveryN = 4;
            regoBill.IsActive = false;
            var holidayBill = Bill(holiday.Id, "Holiday", 300_000, SchedulePatternKind.Once, "2027-03-01");
            holidayBill.Anchor = new DateOnly(2027, 3, 1);
            holidayBill.SaveFrom = new DateOnly(2026, 6, 1);
            var concertBill = Bill(concert.Id, "Concert", 20_000, SchedulePatternKind.Once, "2026-12-01");
            concertBill.Anchor = new DateOnly(2026, 12, 1);
            concertBill.SaveFrom = new DateOnly(2026, 10, 1);
            var behindPhone = Bill(phone.Id, "Phone", 9_900, SchedulePatternKind.MonthlyLastDay, "2026-01-01");
            behindPhone.EveryN = 1;
            var waterBill = Bill(water.Id, "Water", 4_000, SchedulePatternKind.TwiceMonthly, "2026-10-01");
            waterBill.DayOfMonth = 1;
            waterBill.SecondDayOfMonth = 15;
            waterBill.WeekendRule = WeekendRule.NextWeekday;
            var councilBill = Bill(council.Id, "Council", 45_000, SchedulePatternKind.MonthlyNthWeekday, "2026-10-01");
            councilBill.Anchor = new DateOnly(2026, 10, 1);
            councilBill.EveryN = 3;
            councilBill.Nth = WeekOfMonth.Second;
            councilBill.Weekday = DayOfWeek.Monday;
            var insuranceBill = Bill(insurance.Id, "Insurance", 120_000, SchedulePatternKind.MonthlyLastDay, "2026-07-01");
            insuranceBill.Anchor = new DateOnly(2026, 7, 1);
            insuranceBill.EveryN = 12;
            insuranceBill.OffsetDays = 3;
            // Unreadable: a one-off without its save-from month.
            var oddBill = Bill(odd.Id, "Odd", 1_000, SchedulePatternKind.Once, "2027-02-01");
            oddBill.Anchor = new DateOnly(2027, 2, 1);
            db.AddRange(rentBill, regoBill, holidayBill, concertBill, behindPhone, waterBill, councilBill, insuranceBill, oddBill);

            var salary = new ScheduledItem
            {
                Kind = ScheduledKind.Pay, Name = "Salary", AmountCents = 320_000, Pattern = SchedulePatternKind.EveryNWeeks, Anchor = new DateOnly(2026, 12, 11),
                EveryN = 2, StartDate = new DateOnly(2026, 11, 27), WeekendRule = WeekendRule.PreviousWeekday,
            };
            var bonus = new ScheduledItem
            {
                Kind = ScheduledKind.Pay, Name = "Bonus", AmountCents = 50_000, Pattern = SchedulePatternKind.MonthlyOnDay, Anchor = new DateOnly(2026, 6, 1),
                EveryN = 6, DayOfMonth = 15, OffsetDays = 1, StartDate = new DateOnly(2026, 6, 1), IsActive = false,
            };
            // Unreadable: a save-from month on a pay that repeats.
            var strange = new ScheduledItem
            {
                Kind = ScheduledKind.Pay, Name = "Strange", AmountCents = 1_000, Pattern = SchedulePatternKind.MonthlyOnDay, EveryN = 1, DayOfMonth = 3,
                StartDate = new DateOnly(2026, 1, 1), SaveFrom = new DateOnly(2026, 1, 1),
            };
            db.AddRange(salary, bonus, strange);

            var corner = new Payee { Name = "Corner Shop", CategoryChoice = CategoryChoice.LastUsed, PaymentAccountId = s.Visa };
            var framer = new Payee { Name = "Unused Framer" };
            var fed = new Payee { Name = "BANK THING 0042", IsProvisional = true };
            db.AddRange(corner, framer, fed);
            db.AddRange(
                new PayeeName { PayeeId = corner.Id, Name = "Corner Shop", NormalisedName = "CORNER SHOP" },
                new PayeeName { PayeeId = corner.Id, Name = "CORNER SHOP  123", NormalisedName = "CORNER SHOP 123" },
                new PayeeName { PayeeId = framer.Id, Name = "Unused Framer", NormalisedName = "UNUSED FRAMER" },
                new PayeeName { PayeeId = fed.Id, Name = "BANK THING 0042", NormalisedName = "BANK THING 0042" });
            db.AddRange(
                new PayeeRule { Kind = PayeeRuleKind.Contains, Text = "corner", NormalisedText = "CORNER", PayeeId = corner.Id, CreatedAt = DateTimeOffset.UnixEpoch },
                new PayeeRule { Kind = PayeeRuleKind.Equals, Text = "BANK THING", NormalisedText = "BANK THING", PayeeId = fed.Id, CreatedAt = DateTimeOffset.UnixEpoch });
            await db.SaveChangesAsync();
            s.CornerShop = corner.Id;
            s.Food = food.Id;
            s.Car = car.Id;
            s.Holiday = holiday.Id;
        }, s.Id);
        return s;
    }

    [Fact]
    public async Task Categories_needs_pays_payees_and_rules_come_across_and_nothing_else_does()
    {
        using var app = new FixedDateApp(Today);
        var source = await SeedAsync(app);

        var created = await CreatedAsync(app.Api.Client, "Copy", source.Id);
        var id = created.Id();

        // The loan's repayment stays behind uncounted: it comes with the loan when it is added.
        // 4 groups (Shopping's, Living, Empty, the card group as an ordinary group); 20 categories; 10 needs; 2 pays; 2 payees; 1 rule; left out:
        // the parent's, the buffer's, the unreadable and the too-large need rows, the passed and the unreadable one-offs, the loan's
        // repayment and the unreadable pay.
        Assert.Equal("groups=4 categories=20 needs=10 pays=2 payees=2 rules=1 leftOut=7", Counts(created));
        Assert.Equal("tuesday", created.Str("weekCountWeekday"));
        Assert.Equal("Copy", created.Str("name"));

        await app.WithDbAsync(async db =>
        {
            var groups = await db.Set<CategoryGroup>().AsNoTracking().ToListAsync();
            Assert.Equal(4, groups.Count);
            Assert.Contains(groups, g => g.Name == "Living" && g.SortOrder == 2);
            Assert.Contains(groups, g => g.Name == "Empty" && g.SortOrder == 5);
            Assert.Contains(groups, g => g.Name == "Shopping group");
            Assert.All(groups, g => { Assert.Null(g.SystemKind); Assert.Null(g.ExternalId); });

            var cats = await db.Set<Category>().AsNoTracking().ToListAsync();
            Assert.Equal(20, cats.Count);
            Assert.All(cats, c => { Assert.Equal(CategoryKind.Normal, c.Kind); Assert.Null(c.ExternalId); });
            var byName = cats.ToDictionary(c => c.Name);
            Assert.DoesNotContain("Visa", byName.Keys);
            Assert.DoesNotContain("Car loan", byName.Keys);
            Assert.Equal(byName["Car"].Id, byName["Rego"].ParentId);
            Assert.Equal(byName["Car"].Id, byName["Tyres"].ParentId);
            Assert.Equal(byName["Kids"].Id, byName["Shoes"].ParentId);
            Assert.True(byName["Tyres"].IsHidden);
            Assert.Equal(CategoryPriority.Flexible, byName["Tyres"].Priority);
            Assert.Equal(CategoryPriority.Critical, byName["Food"].Priority);
            Assert.Equal(2, byName["Tyres"].SortOrder);
            Assert.True(byName["Buffer"].IsMonthlyBuffer);
            Assert.Equal(byName["Food"].GroupId, byName["Rent"].GroupId);
            Assert.Equal("Living", groups.Single(g => g.Id == byName["Food"].GroupId).Name);
            Assert.NotEqual(byName["Food"].GroupId, byName["Fees"].GroupId);
            Assert.Equal(9, byName["Fees"].SortOrder);

            var needs = await db.Set<NeedRow>().AsNoTracking().ToListAsync();
            string NeedOf(string name) => needs.Where(n => n.CategoryId == byName[name].Id).Select(n => $"{n.Kind} {n.AmountCents} {n.Mode}").SingleOrDefault() ?? "none";
            Assert.Equal("Weekly 15000 TopUp", NeedOf("Food"));
            Assert.Equal("Monthly 5000 SetAside", NeedOf("Tyres"));
            Assert.Equal("Fortnightly 3000 TopUp", NeedOf("Gym"));
            Assert.Equal("Monthly 6500 TopUp", NeedOf("Phone"));
            Assert.Equal(["Fortnightly", "Monthly", "Monthly", "Weekly"], needs.Select(n => n.Kind.ToString()).Order());

            var items = await db.Set<ScheduledItem>().AsNoTracking().ToListAsync();
            string ItemOf(ScheduledItem i) => string.Join("|", i.Kind, i.Name, i.AmountCents, i.Mode, i.StartDate.ToString("yyyy-MM-dd"), i.IsActive, i.Pattern,
                i.Anchor?.ToString("yyyy-MM-dd"), i.SaveFrom?.ToString("yyyy-MM-dd"), i.EveryN, i.DayOfMonth, i.SecondDayOfMonth, i.Nth, i.Weekday, i.OffsetDays,
                i.WeekendRule, i.SwitchedOffByClose);
            string BillOf(string name) => ItemOf(items.Single(i => i.CategoryId == byName[name].Id));
            Assert.Equal("Bill|Rent|180000|SetAside|2026-11-01|True|MonthlyOnDay|2026-11-01||1|20||||-2|PreviousWeekday|False", BillOf("Rent"));
            Assert.Equal("Bill|Rego|80000|TopUp|2026-12-04|False|EveryNWeeks|2026-12-04||4|||||0|None|False", BillOf("Rego"));
            // A one-off keeps its date; its save-from month becomes today's month.
            Assert.Equal("Bill|Holiday|300000|TopUp|2027-03-01|True|Once|2027-03-01|2026-12-01||||||0|None|False", BillOf("Holiday"));
            Assert.Equal("Bill|Water|4000|TopUp|2026-10-01|True|TwiceMonthly||||1|15|||0|NextWeekday|False", BillOf("Water"));
            Assert.Equal("Bill|Council|45000|TopUp|2026-10-01|True|MonthlyNthWeekday|2026-10-01||3|||Second|Monday|0|None|False", BillOf("Council"));
            Assert.Equal("Bill|Insurance|120000|TopUp|2026-07-01|True|MonthlyLastDay|2026-07-01||12|||||3|None|False", BillOf("Insurance"));
            Assert.DoesNotContain(items, i => i.CategoryId == byName["Phone"].Id); // the bill behind a Need row stays behind
            Assert.DoesNotContain(items, i => i.CategoryId == byName["Concert"].Id);
            Assert.DoesNotContain(items, i => i.CategoryId == byName["Odd"].Id);
            Assert.Equal(6, items.Count(i => i.Kind == ScheduledKind.Bill));
            Assert.Equal(
                ["Pay|Bonus|50000|TopUp|2026-06-01|False|MonthlyOnDay|2026-06-01||6|15||||1|None|False",
                 "Pay|Salary|320000|TopUp|2026-11-27|True|EveryNWeeks|2026-12-11||2|||||0|PreviousWeekday|False"],
                items.Where(i => i.Kind == ScheduledKind.Pay).Select(ItemOf).Order(StringComparer.Ordinal));
            Assert.All(items.Where(i => i.Kind == ScheduledKind.Pay), i => Assert.Null(i.CategoryId));

            var payees = await db.Set<Payee>().AsNoTracking().ToListAsync();
            Assert.Equal(["Corner Shop", "Unused Framer"], payees.Select(p => p.Name).Order(StringComparer.Ordinal));
            Assert.All(payees, p => { Assert.False(p.IsProvisional); Assert.Null(p.PaymentAccountId); });
            var corner = payees.Single(p => p.Name == "Corner Shop");
            Assert.Equal(CategoryChoice.LastUsed, corner.CategoryChoice);
            var names = await db.Set<PayeeName>().AsNoTracking().ToListAsync();
            Assert.Equal(["CORNER SHOP  123/CORNER SHOP 123", "Corner Shop/CORNER SHOP"],
                names.Where(n => n.PayeeId == corner.Id).Select(n => $"{n.Name}/{n.NormalisedName}").Order(StringComparer.Ordinal));
            Assert.Equal(3, names.Count);
            var rule = Assert.Single(await db.Set<PayeeRule>().AsNoTracking().ToListAsync());
            Assert.Equal($"{PayeeRuleKind.Contains} corner CORNER {corner.Id}", $"{rule.Kind} {rule.Text} {rule.NormalisedText} {rule.PayeeId}");

            // Nothing else comes: no account, transaction, allocation, tombstone, alias, mark or any other budget data.
            foreach (var type in BudgetOwnedTypes(db).Except(Copied))
                Assert.True(await CountAsync(db, type) == 0, $"{type.Name} came across");
            Assert.False(await db.Set<AssistantKey>().AnyAsync(k => k.BudgetId == id));
        }, id);
    }

    /// <summary>The kinds of budget data a copy writes; every other kind must stay empty.</summary>
    private static readonly Type[] Copied =
        [typeof(CategoryGroup), typeof(Category), typeof(NeedRow), typeof(ScheduledItem), typeof(Payee), typeof(PayeeName), typeof(PayeeRule)];

    private static IEnumerable<Type> BudgetOwnedTypes(AppDbContext db) =>
        db.Model.GetEntityTypes().Select(e => e.ClrType).Where(t => typeof(IBudgetOwned).IsAssignableFrom(t)).Distinct();

    private static Task<int> CountAsync(AppDbContext db, Type type) =>
        (Task<int>)typeof(BudgetCopyTests).GetMethod(nameof(CountOf), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type).Invoke(null, [db])!;

    private static Task<int> CountOf<T>(AppDbContext db) where T : class => db.Set<T>().CountAsync();

    private static async Task<List<object>> RowsOf(AppDbContext db, Type type, Guid budgetId) =>
        await ((Task<List<object>>)typeof(BudgetCopyTests).GetMethod(nameof(AllRowsOf), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type).Invoke(null, [db, budgetId])!);

    private static async Task<List<object>> AllRowsOf<T>(AppDbContext db, Guid budgetId) where T : class, IBudgetOwned =>
        (await db.Set<T>().IgnoreQueryFilters().AsNoTracking().Where(r => r.BudgetId == budgetId).ToListAsync()).Cast<object>().ToList();

    private static IEnumerable<Guid> GuidsIn(object row) => row.GetType().GetProperties()
        .Where(p => p.PropertyType == typeof(Guid) || p.PropertyType == typeof(Guid?))
        .Select(p => p.GetValue(row)).OfType<Guid>();

    /// <summary>Every row of every kind of budget data in a budget, read without the filter, as text.</summary>
    private static async Task<string> DumpAsync(AppDbContext db, Guid budgetId)
    {
        var lines = new List<string>();
        foreach (var type in BudgetOwnedTypes(db).OrderBy(t => t.Name, StringComparer.Ordinal))
            foreach (var row in await RowsOf(db, type, budgetId))
                lines.Add($"{type.Name} {JsonSerializer.Serialize(row, type)}");
        return string.Join("\n", lines.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_new_budget_names_no_id_of_the_source_and_the_source_is_unchanged()
    {
        using var app = new FixedDateApp(Today);
        var source = await SeedAsync(app);
        var sourceIds = new HashSet<Guid>();
        string before = "";
        await app.WithDbAsync(async db =>
        {
            foreach (var type in BudgetOwnedTypes(db))
                foreach (var row in await RowsOf(db, type, source.Id)) sourceIds.UnionWith(GuidsIn(row));
            before = await DumpAsync(db, source.Id);
        });
        sourceIds.Remove(source.Id);
        var api = app.Api.ForBudget(source.Id);
        var monthBefore = (await api.Get("/api/budget/2026-12")).GetRawText();

        var id = (await CreatedAsync(app.Api.Client, "Copy", source.Id)).Id();

        await app.WithDbAsync(async db =>
        {
            var copiedRows = 0;
            foreach (var type in BudgetOwnedTypes(db))
                foreach (var row in await RowsOf(db, type, id))
                {
                    copiedRows++;
                    Assert.DoesNotContain(GuidsIn(row), sourceIds.Contains);
                }
            Assert.True(copiedRows > 30);
            Assert.Equal(before, await DumpAsync(db, source.Id));
        });
        Assert.Equal(monthBefore, (await api.Get("/api/budget/2026-12")).GetRawText());
    }

    /// <summary>The same needs and pays, typed through the API, on a budget whose weekday is not Friday.</summary>
    private static async Task TypeNeedsAsync(TestApi api)
    {
        await api.Ok(api.Put("/api/settings", new { weekCountWeekday = "wednesday" }));
        var living = await api.CreateGroup("Living");
        var food = await api.CreateCategory(living, "Food");
        var gym = await api.CreateCategory(living, "Gym");
        var phone = await api.CreateCategory(living, "Phone");
        var savings = await api.CreateCategory(living, "Savings");
        var rent = await api.CreateCategory(living, "Rent");
        var water = await api.CreateCategory(living, "Water");
        var holiday = await api.CreateCategory(living, "Holiday");
        await api.Ok(api.Put($"/api/categories/{food}/need", new { kind = "weekly", amountCents = 15_000 }));
        await api.Ok(api.Put($"/api/categories/{gym}/need", new { kind = "fortnightly", amountCents = 3_000 }));
        await api.Ok(api.Put($"/api/categories/{phone}/need", new { kind = "monthly", amountCents = 6_500 }));
        await api.Ok(api.Put($"/api/categories/{savings}/need", new { kind = "monthly", amountCents = 20_000, mode = "setAside" }));
        await api.Ok(api.Post("/api/scheduled-items", new
        {
            kind = "bill", name = "Rent", amountCents = 180_000, categoryId = rent, startDate = "2026-11-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 20, offsetDays = -2, weekendRule = "previousWeekday" },
        }));
        await api.Ok(api.Post("/api/scheduled-items", new
        {
            kind = "bill", name = "Water", amountCents = 4_000, categoryId = water, startDate = "2026-10-01", mode = "setAside",
            schedule = new { pattern = "everyNWeeks", anchor = "2026-12-03", everyN = 3, weekendRule = "nextWeekday" },
        }));
        await api.Ok(api.Put($"/api/categories/{holiday}/need", new
        {
            kind = "byDate", amountCents = 300_000, byDate = new { repeat = "once", nextDue = "2027-04-01", saveFrom = "2026-12", isActive = true },
        }));
        await api.Ok(api.Post("/api/scheduled-items", new
        {
            kind = "pay", name = "Salary", amountCents = 320_000, startDate = "2026-11-27",
            schedule = new { pattern = "everyNWeeks", anchor = "2026-12-11", everyN = 2 },
        }));
    }

    [Fact]
    public async Task Each_copied_need_reads_as_the_same_need_typed_into_a_fresh_budget_with_the_same_weekday()
    {
        using var app = new FixedDateApp(Today);
        var source = app.Api.ForBudget(await BudgetKit.CreateBudgetAsync(app.Api.Client, "Source"));
        await TypeNeedsAsync(source);
        var typed = app.Api.ForBudget(await BudgetKit.CreateBudgetAsync(app.Api.Client, "Typed"));
        await TypeNeedsAsync(typed);

        var created = await CreatedAsync(app.Api.Client, "Copy", source.BudgetId, payees: false);
        Assert.Equal("groups=1 categories=7 needs=7 pays=1 payees=0 rules=0 leftOut=0", Counts(created));
        Assert.Equal("wednesday", created.Str("weekCountWeekday"));
        var copy = app.Api.ForBudget(created.Id());

        foreach (var month in new[] { "2026-12", "2027-01", "2027-04" })
            Assert.Equal(BudgetKit.WithoutIds((await typed.Get($"/api/budget/{month}")).GetRawText()),
                BudgetKit.WithoutIds((await copy.Get($"/api/budget/{month}")).GetRawText()));
        Assert.Equal(BudgetKit.WithoutIds((await typed.Get("/api/budget/2026-12/runway")).GetRawText()),
            BudgetKit.WithoutIds((await copy.Get("/api/budget/2026-12/runway")).GetRawText()));
    }

    [Fact]
    public async Task Only_categories_or_only_payees_bring_only_those()
    {
        using var app = new FixedDateApp(Today);
        var source = await SeedAsync(app);

        var cats = await CreatedAsync(app.Api.Client, "Categories only", source.Id, payees: false);
        Assert.Equal("groups=4 categories=20 needs=10 pays=2 payees=0 rules=0 leftOut=7", Counts(cats));
        await app.WithDbAsync(async db =>
        {
            Assert.False(await db.Set<Payee>().AnyAsync());
            Assert.False(await db.Set<PayeeName>().AnyAsync());
            Assert.False(await db.Set<PayeeRule>().AnyAsync());
        }, cats.Id());

        var payees = await CreatedAsync(app.Api.Client, "Payees only", source.Id, categories: false);
        Assert.Equal("groups=0 categories=0 needs=0 pays=0 payees=2 rules=1 leftOut=0", Counts(payees));
        Assert.Equal("friday", payees.Str("weekCountWeekday"));
        await app.WithDbAsync(async db =>
        {
            Assert.False(await db.Set<CategoryGroup>().AnyAsync());
            Assert.False(await db.Set<Category>().AnyAsync());
            Assert.False(await db.Set<ScheduledItem>().AnyAsync());
            Assert.Equal(2, await db.Set<Payee>().CountAsync());
        }, payees.Id());
    }

    [Fact]
    public async Task Without_from_the_answer_carries_no_copied_counts()
    {
        using var app = new FixedDateApp(Today);
        var response = await app.Api.Client.PostAsJsonAsync("/api/budgets", new { name = "Plain" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.False(body.TryGetProperty("copied", out _));
    }

    [Fact]
    public async Task Neither_tick_no_source_or_an_unknown_source_is_400_and_creates_nothing()
    {
        using var app = new FixedDateApp(Today);
        var source = await SeedAsync(app);
        var count = (await BudgetKit.BudgetsAsync(app.Api.Client)).Count;

        var neither = await TestApi.Problem(await Create(app.Api.Client, "Nothing", source.Id, false, false), HttpStatusCode.BadRequest);
        Assert.Contains("Choose what to keep", neither, StringComparison.Ordinal);
        await TestApi.Problem(await Create(app.Api.Client, "No source", null, true, true), HttpStatusCode.BadRequest);
        var unknown = Guid.NewGuid();
        var refused = await TestApi.Problem(await Create(app.Api.Client, "Unknown", unknown, true, true), HttpStatusCode.BadRequest);
        Assert.Contains("That budget no longer exists.", refused, StringComparison.Ordinal);
        Assert.DoesNotContain(unknown.ToString(), refused, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(count, (await BudgetKit.BudgetsAsync(app.Api.Client)).Count);
    }

    [Fact]
    public async Task A_source_deleted_before_the_copy_answers_400_and_writes_nothing()
    {
        using var app = new FixedDateApp(Today);
        var source = await SeedAsync(app);
        await using (var scope = app.Services.CreateAsyncScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<BudgetRemoval>().DeleteAsync(source.Id, CancellationToken.None));

        await TestApi.Problem(await Create(app.Api.Client, "Too late", source.Id, true, true), HttpStatusCode.BadRequest);

        Assert.DoesNotContain(await BudgetKit.BudgetsAsync(app.Api.Client), b => b.Name == "Too late");
    }

    [Fact]
    public async Task A_member_cannot_make_a_budget_from_another()
    {
        using var app = new FixedDateApp(Today);
        var memberId = await BudgetKit.AddUserAsync(app.Services, "copy.member");
        await BudgetKit.GrantAsync(app.Services, memberId, TestHost.DefaultBudgetId);
        var member = app.ClientAs(memberId);

        Assert.Equal(HttpStatusCode.Forbidden, (await Create(member, "Mine", TestHost.DefaultBudgetId, true, true)).StatusCode);
    }

    [Fact]
    public async Task A_name_already_taken_is_409_and_writes_nothing()
    {
        using var app = new FixedDateApp(Today);
        var source = await SeedAsync(app);
        var before = (await BudgetKit.BudgetsAsync(app.Api.Client)).Count;

        await TestApi.Problem(await Create(app.Api.Client, "source", source.Id, true, true), HttpStatusCode.Conflict);

        Assert.Equal(before, (await BudgetKit.BudgetsAsync(app.Api.Client)).Count);
    }

    [Fact]
    public async Task A_name_taken_between_the_check_and_the_save_is_409_and_leaves_no_copied_row()
    {
        Guid? raced = null;
        IServiceProvider? services = null;
        var hook = new SaveHook(db => db.ChangeTracker.Entries<BudgetRow>().Any(e => e.State == EntityState.Added && e.Entity.Name == "Raced"), async () =>
        {
            await using var scope = services!.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var other = BudgetRow.Create("RACED", DateTimeOffset.UnixEpoch);
            db.Add(other);
            await db.SaveChangesAsync();
            raced = other.Id;
        });
        using var app = new FixedDateApp(Today, hook);
        services = app.Services;
        var source = await SeedAsync(app);

        var refused = await TestApi.Problem(await Create(app.Api.Client, "Raced", source.Id, true, true), HttpStatusCode.Conflict);

        Assert.True(hook.Ran);
        Assert.Contains("Another budget already has that name.", refused, StringComparison.Ordinal);
        var budgets = await BudgetKit.BudgetsAsync(app.Api.Client);
        Assert.Equal(raced, Assert.Single(budgets, b => b.Name.Equals("raced", StringComparison.OrdinalIgnoreCase)).Id);
        await app.WithDbAsync(async db =>
        {
            var known = budgets.Select(b => b.Id).ToList();
            Assert.False(await db.Set<Category>().IgnoreQueryFilters().AnyAsync(c => !known.Contains(c.BudgetId)));
            Assert.False(await db.Set<Category>().IgnoreQueryFilters().AnyAsync(c => c.BudgetId == raced));
        });
    }

    /// <summary>Points the insert of payee rules at a table that does not exist, so the save reaches the database and fails there.</summary>
    private sealed class BreakRuleInsert : DbCommandInterceptor
    {
        public bool On { get; set; }
        public bool Broke { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Break(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Break(command);
            return ValueTask.FromResult(result);
        }

        private void Break(DbCommand command)
        {
            if (!On || !command.CommandText.Contains("INSERT INTO \"PayeeRules\"", StringComparison.Ordinal)) return;
            command.CommandText = command.CommandText.Replace("INSERT INTO \"PayeeRules\"", "INSERT INTO \"PayeeRulesMissing\"", StringComparison.Ordinal);
            Broke = true;
        }
    }

    [Fact]
    public async Task Any_other_failed_save_is_500_and_leaves_no_budget()
    {
        var breaker = new BreakRuleInsert();
        using var app = new FixedDateApp(Today, breaker);
        var source = await SeedAsync(app);
        var before = await BudgetKit.BudgetsAsync(app.Api.Client);
        breaker.On = true;

        var response = await Create(app.Api.Client, "Broken", source.Id, true, true);

        Assert.True(breaker.Broke);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(before.Select(b => b.Id), (await BudgetKit.BudgetsAsync(app.Api.Client)).Select(b => b.Id));
        await app.WithDbAsync(async db =>
        {
            var known = before.Select(b => b.Id).ToList();
            Assert.False(await db.Set<Category>().IgnoreQueryFilters().AnyAsync(c => !known.Contains(c.BudgetId)));
            Assert.False(await db.Set<Payee>().IgnoreQueryFilters().AnyAsync(c => !known.Contains(c.BudgetId)));
        });
    }

    /// <summary>Points the update of budgets at a table that does not exist, so a rename's save reaches the database and fails there.</summary>
    private sealed class BreakBudgetUpdate : DbCommandInterceptor
    {
        public bool On { get; set; }
        public bool Broke { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Break(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Break(command);
            return ValueTask.FromResult(result);
        }

        private void Break(DbCommand command)
        {
            if (!On || !command.CommandText.Contains("UPDATE \"Budgets\"", StringComparison.Ordinal)) return;
            command.CommandText = command.CommandText.Replace("UPDATE \"Budgets\"", "UPDATE \"BudgetsMissing\"", StringComparison.Ordinal);
            Broke = true;
        }
    }

    [Fact]
    public async Task A_rename_whose_save_fails_other_than_on_the_name_is_500_not_name_taken()
    {
        var breaker = new BreakBudgetUpdate();
        using var app = new FixedDateApp(Today, breaker);
        var id = await BudgetKit.CreateBudgetAsync(app.Api.Client, "Before");
        breaker.On = true;

        var response = await app.Api.Client.PatchAsJsonAsync($"/api/budgets/{id}", new { name = "After" });

        Assert.True(breaker.Broke);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        breaker.On = false;
        Assert.Equal("Before", Assert.Single(await BudgetKit.BudgetsAsync(app.Api.Client), b => b.Id == id).Name);
    }

    [Fact]
    public async Task A_rename_onto_a_name_taken_between_the_check_and_the_save_is_409()
    {
        IServiceProvider? services = null;
        var hook = new SaveHook(db => db.ChangeTracker.Entries<BudgetRow>().Any(e => e.State == EntityState.Modified && e.Entity.Name == "Wanted"), async () =>
        {
            await using var scope = services!.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Add(BudgetRow.Create("WANTED", DateTimeOffset.UnixEpoch));
            await db.SaveChangesAsync();
        });
        using var app = new FixedDateApp(Today, hook);
        services = app.Services;
        var id = await BudgetKit.CreateBudgetAsync(app.Api.Client, "Mine");

        var refused = await TestApi.Problem(await app.Api.Client.PatchAsJsonAsync($"/api/budgets/{id}", new { name = "Wanted" }), HttpStatusCode.Conflict);

        Assert.True(hook.Ran);
        Assert.Contains("Another budget already has that name.", refused, StringComparison.Ordinal);
    }

    /// <summary>Runs <see cref="Race"/> once, just before the reader's query of needs.</summary>
    private sealed class BeforeNeedsRead : DbCommandInterceptor
    {
        public Func<DbContext, Task>? Race { get; set; }
        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!Ran && Race is not null && command.CommandText.Contains(BudgetCopy.NeedsTag, StringComparison.Ordinal))
            {
                Ran = true;
                await Race(eventData.Context!);
            }
            return result;
        }
    }

    [Fact]
    public async Task The_readers_scope_refuses_a_save()
    {
        var hook = new BeforeNeedsRead();
        Exception? refused = null;
        hook.Race = async db =>
        {
            var row = new CategoryGroup { Name = "Sneaked in" };
            db.Add(row);
            try { await db.SaveChangesAsync(); }
            catch (InvalidOperationException e) { refused = e; }
            db.Entry(row).State = EntityState.Detached;
        };
        using var app = new FixedDateApp(Today, hook);
        var source = await SeedAsync(app);

        var created = await CreatedAsync(app.Api.Client, "Copy", source.Id);

        Assert.True(hook.Ran);
        Assert.NotNull(refused);
        Assert.Equal(4, created.GetProperty("copied").GetProperty("groups").GetInt32());
        await app.WithDbAsync(async db => Assert.False(await db.Set<CategoryGroup>().IgnoreQueryFilters().AnyAsync(g => g.Name == "Sneaked in")));
    }

    [Fact]
    public async Task The_reader_asks_for_a_repeatable_read_on_postgres_and_begins_its_own_deferred_one_on_sqlite()
    {
        var levels = new BankFeed.TransactionLevels();
        using var app = new FixedDateApp(Today, levels);
        var source = await SeedAsync(app);
        levels.Clear();

        await CreatedAsync(app.Api.Client, "Copy", source.Id);

        // On sqlite EF Core's own begin is BEGIN IMMEDIATE, which takes the write lock, so the reader begins a deferred transaction
        // on the connection and hands it to EF: none is begun through EF.
        var postgres = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TEST_POSTGRES"));
        Assert.Equal(postgres, levels.Seen.Contains(System.Data.IsolationLevel.RepeatableRead));
        Assert.DoesNotContain(System.Data.IsolationLevel.Serializable, levels.Seen);
    }

    [PostgresFact]
    public async Task A_write_to_the_source_between_two_of_the_readers_reads_does_not_reach_the_template()
    {
        var hook = new BeforeNeedsRead();
        using var app = new FixedDateApp(Today, hook);
        var source = app.Api.ForBudget(await BudgetKit.CreateBudgetAsync(app.Api.Client, "Source"));
        var food = await source.NewCategory("Food");
        hook.Race = async _ =>
        {
            await source.Ok(source.Put($"/api/categories/{food}/need", new { kind = "weekly", amountCents = 15_000 }));
            var late = await source.NewCategory("Late");
            await source.Ok(source.Put($"/api/categories/{late}/need", new { kind = "monthly", amountCents = 2_000 }));
        };

        var created = await CreatedAsync(app.Api.Client, "Copy", source.BudgetId);

        Assert.True(hook.Ran);
        Assert.Equal("groups=1 categories=1 needs=0 pays=0 payees=0 rules=0 leftOut=0", Counts(created));
    }

    /// <summary>Counts the queries (SELECT commands) sent while switched on.</summary>
    private sealed class QueryCount : DbCommandInterceptor
    {
        public bool On { get; set; }
        public int Count { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (On && command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)) Count++;
            return ValueTask.FromResult(result);
        }
    }

    private static async Task<Guid> SourceOfSizeAsync(FixedDateApp app, string name, int size)
    {
        var id = await BudgetKit.CreateBudgetAsync(app.Api.Client, name);
        await app.WithDbAsync(async db =>
        {
            for (var g = 0; g < size; g++)
            {
                var group = new CategoryGroup { Name = $"Group {g}", SortOrder = g };
                db.Add(group);
                var parent = new Category { GroupId = group.Id, Name = $"Parent {g}", SortOrder = 0 };
                db.Add(parent);
                for (var c = 0; c < size; c++)
                {
                    var leaf = new Category { GroupId = group.Id, ParentId = c % 2 == 0 ? parent.Id : null, Name = $"Leaf {g}.{c}", SortOrder = c + 1 };
                    db.Add(leaf);
                    if (c % 3 == 0) db.Add(new NeedRow { CategoryId = leaf.Id, Kind = NeedKind.Monthly, AmountCents = 1_000 + c });
                    else
                    {
                        var bill = Bill(leaf.Id, $"Bill {g}.{c}", 2_000, SchedulePatternKind.MonthlyOnDay, "2026-11-01");
                        bill.EveryN = 1;
                        bill.DayOfMonth = 1 + c;
                        db.Add(bill);
                    }
                }
                db.Add(new ScheduledItem { Kind = ScheduledKind.Pay, Name = $"Pay {g}", AmountCents = 9_000, Pattern = SchedulePatternKind.EveryNWeeks, Anchor = new DateOnly(2026, 12, 4), EveryN = 2, StartDate = new DateOnly(2026, 11, 1) });
                var payee = new Payee { Name = $"Payee {g}" };
                db.Add(payee);
                for (var n = 0; n < size; n++) db.Add(new PayeeName { PayeeId = payee.Id, Name = $"Payee {g} name {n}", NormalisedName = $"PAYEE {g} NAME {n}" });
                db.Add(new PayeeName { PayeeId = payee.Id, Name = $"Payee {g}", NormalisedName = $"PAYEE {g}" });
                for (var r = 0; r < size; r++)
                    db.Add(new PayeeRule { Kind = PayeeRuleKind.Contains, Text = $"P{g} R{r}", NormalisedText = $"P{g} R{r}", PayeeId = payee.Id, CreatedAt = DateTimeOffset.UnixEpoch });
            }
            await db.SaveChangesAsync();
        }, id);
        return id;
    }

    [Fact]
    public async Task A_copy_reads_the_source_with_a_fixed_number_of_queries()
    {
        var queries = new QueryCount();
        using var app = new FixedDateApp(Today, queries);
        var small = await SourceOfSizeAsync(app, "Small", 1);
        var large = await SourceOfSizeAsync(app, "Large", 6);

        queries.On = true;
        var fromSmall = await CreatedAsync(app.Api.Client, "From small", small);
        var smallQueries = queries.Count;
        queries.Count = 0;
        var fromLarge = await CreatedAsync(app.Api.Client, "From large", large);
        var largeQueries = queries.Count;
        queries.On = false;

        Assert.Equal("groups=1 categories=2 needs=1 pays=1 payees=1 rules=1 leftOut=0", Counts(fromSmall));
        Assert.Equal("groups=6 categories=42 needs=36 pays=6 payees=6 rules=36 leftOut=0", Counts(fromLarge));
        Assert.Equal(smallQueries, largeQueries);
    }

    [Fact]
    public async Task The_copy_is_logged_with_both_budgets_ids_the_ticks_and_the_counts_only()
    {
        using var logged = new Logging.LoggedApp();
        var client = logged.Client();
        var sourceId = await BudgetKit.CreateBudgetAsync(client, "Logged source");
        var api = new TestApi(client, sourceId);
        await api.NewCategory("Secret Name");

        var created = await CreatedAsync(client, "Logged copy", sourceId, payees: false);

        var record = Assert.Single(logged.Logs.Where("Budget copied"));
        Assert.Equal(created.Id(), record["BudgetId"]);
        Assert.Equal(sourceId, record["SourceId"]);
        Assert.Equal(true, record["Categories"]);
        Assert.Equal(false, record["Payees"]);
        Assert.Equal(1, record["CategoryCount"]);
        Assert.DoesNotContain("Secret Name", logged.Logs.Everything, StringComparison.Ordinal);
        Assert.DoesNotContain("Logged copy", logged.Logs.Everything, StringComparison.Ordinal);
    }

    [Fact]
    public void The_copy_is_written_only_from_creating_a_budget()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Budgeting.sln"))) root = root.Parent;
        var api = Path.Combine(root!.FullName, "src", "Api");
        var callers = Directory.EnumerateFiles(api, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadAllLines(f).Select(l => (File: Path.GetFileName(f), Line: l)))
            .Where(x => x.Line.Contains("BudgetCopy.WriteAsync(", StringComparison.Ordinal) && !x.Line.TrimStart().StartsWith("///", StringComparison.Ordinal))
            .ToList();
        var call = Assert.Single(callers);
        Assert.Equal("BudgetsFeature.cs", call.File);
        var feature = File.ReadAllText(Path.Combine(api, "Budgets", "BudgetsFeature.cs"));
        var create = feature.IndexOf("private static async Task<IResult> CreateAsync(", StringComparison.Ordinal);
        var next = feature.IndexOf("private static async Task<IResult> RenameAsync(", StringComparison.Ordinal);
        var at = feature.IndexOf("BudgetCopy.WriteAsync(", StringComparison.Ordinal);
        Assert.True(create >= 0 && at > create && at < next, "BudgetCopy.WriteAsync is called only from POST /budgets (CreateAsync).");
    }
}
