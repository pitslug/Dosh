using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Import;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// One name, one category (owner, 2 December 2026; docs/SPEC.md 4.9): no two categories or line items in a budget share a
/// name, case ignored, when a person adds or renames one. Groups are not counted. The host is shared, so every test uses
/// names of its own. All names are invented.
/// </summary>
public class CategoryNameTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static string Taken(string name, string where, bool hidden = false) =>
        $"There is already a category called {name} (in {where}). Names are used once." + (hidden ? " It is hidden." : "");

    private Task<HttpResponseMessage> Add(Guid groupId, string name, Guid? parentId = null) =>
        _api.Post("/api/categories", new { groupId, parentId, name });

    private Task<HttpResponseMessage> Rename(Guid id, string name) => _api.Patch($"/api/categories/{id}", new { name });

    private async Task<JsonElement> Category(Guid id) =>
        (await _api.Get("/api/categories")).EnumerateArray()
            .SelectMany(g => g.GetProperty("categories").EnumerateArray())
            .SelectMany(c => c.GetProperty("items").EnumerateArray().Prepend(c))
            .Single(c => c.Id() == id);

    private async Task<int> Named(string name, TestApi? api = null) =>
        (await (api ?? _api).Get("/api/categories")).EnumerateArray()
            .SelectMany(g => g.GetProperty("categories").EnumerateArray())
            .SelectMany(c => c.GetProperty("items").EnumerateArray().Prepend(c))
            .Count(c => string.Equals(c.Str("name")?.Trim(), name, StringComparison.OrdinalIgnoreCase));

    private async Task<Guid> PaymentCategoryOf(Guid accountId) => (await _api.Account(accountId)).GetProperty("paymentCategoryId").GetGuid();

    [Fact]
    public async Task Adding_a_category_named_like_one_in_another_group_is_refused_naming_that_group()
    {
        var pets = await _api.CreateGroup("Animals one");
        await _api.CreateCategory(pets, "Pet food");
        var other = await _api.CreateGroup("Shopping one");

        var detail = await TestApi.Problem(await Add(other, "Pet food"), HttpStatusCode.Conflict);

        Assert.Equal(Taken("Pet food", "Animals one"), detail);
        Assert.Equal(1, await Named("Pet food"));
    }

    [Fact]
    public async Task Adding_a_category_named_like_a_line_item_is_refused_naming_its_group_and_category()
    {
        var group = await _api.CreateGroup("Animals two");
        var parent = await _api.CreateCategory(group, "Pets two");
        await _api.CreateCategory(group, "Kibble", parent);
        var other = await _api.CreateGroup("Shopping two");

        var detail = await TestApi.Problem(await Add(other, "Kibble"), HttpStatusCode.Conflict);

        Assert.Equal(Taken("Kibble", "Animals two: Pets two"), detail);
    }

    [Fact]
    public async Task Adding_a_line_item_named_like_a_line_item_under_another_category_is_refused()
    {
        var group = await _api.CreateGroup("House three");
        var garden = await _api.CreateCategory(group, "Garden three");
        await _api.CreateCategory(group, "Hose", garden);
        var otherGroup = await _api.CreateGroup("Car three");
        var car = await _api.CreateCategory(otherGroup, "Car three");

        var detail = await TestApi.Problem(await Add(otherGroup, "Hose", car), HttpStatusCode.Conflict);

        Assert.Equal(Taken("Hose", "House three: Garden three"), detail);
    }

    [Fact]
    public async Task Adding_a_line_item_named_like_a_category_is_refused()
    {
        var group = await _api.CreateGroup("Travel four");
        var trips = await _api.CreateCategory(group, "Trips four");
        await _api.CreateCategory(group, "Flights four");

        var detail = await TestApi.Problem(await Add(group, "flights four", trips), HttpStatusCode.Conflict);

        Assert.Equal(Taken("Flights four", "Travel four"), detail);
    }

    [Fact]
    public async Task Case_and_surrounding_spaces_are_ignored_and_the_existing_name_is_quoted_as_stored()
    {
        var group = await _api.CreateGroup("Health five");
        await _api.CreateCategory(group, "Dentist Five");

        var detail = await TestApi.Problem(await Add(group, "   dENTIST fIVE  "), HttpStatusCode.Conflict);

        Assert.Equal(Taken("Dentist Five", "Health five"), detail);
    }

    [Fact]
    public async Task A_hidden_category_counts_and_the_refusal_says_it_is_hidden()
    {
        var group = await _api.CreateGroup("Old six");
        var old = await _api.CreateCategory(group, "Gym six");
        await _api.Ok(_api.Patch($"/api/categories/{old}", new { isHidden = true }));

        var detail = await TestApi.Problem(await Add(group, "Gym six"), HttpStatusCode.Conflict);

        Assert.Equal(Taken("Gym six", "Old six", hidden: true), detail);
    }

    [Fact]
    public async Task A_hidden_line_item_counts_and_the_refusal_says_it_is_hidden()
    {
        var group = await _api.CreateGroup("Old seven");
        var parent = await _api.CreateCategory(group, "Clubs seven");
        var item = await _api.CreateCategory(group, "Chess seven", parent);
        await _api.Ok(_api.Patch($"/api/categories/{item}", new { isHidden = true }));

        var detail = await TestApi.Problem(await Add(group, "CHESS SEVEN"), HttpStatusCode.Conflict);

        Assert.Equal(Taken("Chess seven", "Old seven: Clubs seven", hidden: true), detail);
    }

    [Fact]
    public async Task Renaming_to_another_categorys_name_is_refused_and_changes_nothing()
    {
        var group = await _api.CreateGroup("Bills eight");
        await _api.CreateCategory(group, "Power eight");
        var water = await _api.CreateCategory(group, "Water eight");

        var detail = await TestApi.Problem(await Rename(water, " power EIGHT"), HttpStatusCode.Conflict);

        Assert.Equal(Taken("Power eight", "Bills eight"), detail);
        Assert.Equal("Water eight", (await Category(water)).Str("name"));
    }

    [Fact]
    public async Task Renaming_a_line_item_to_another_line_items_name_is_refused()
    {
        var group = await _api.CreateGroup("Kids nine");
        var school = await _api.CreateCategory(group, "School nine");
        await _api.CreateCategory(group, "Books nine", school);
        var sport = await _api.CreateCategory(group, "Sport nine");
        var boots = await _api.CreateCategory(group, "Boots nine", sport);

        var detail = await TestApi.Problem(await Rename(boots, "Books nine"), HttpStatusCode.Conflict);

        Assert.Equal(Taken("Books nine", "Kids nine: School nine"), detail);
    }

    [Fact]
    public async Task A_rename_that_changes_only_the_letter_case_of_its_own_name_is_allowed()
    {
        var group = await _api.CreateGroup("Fun ten");
        var games = await _api.CreateCategory(group, "board games ten");

        var renamed = await _api.Ok(Rename(games, "Board Games Ten"));
        Assert.Equal("Board Games Ten", renamed.Str("name"));

        var same = await _api.Ok(Rename(games, "  Board Games Ten "));
        Assert.Equal("Board Games Ten", same.Str("name"));
    }

    [Fact]
    public async Task A_rename_of_a_line_item_to_its_own_name_in_another_case_is_allowed()
    {
        var group = await _api.CreateGroup("Fun eleven");
        var parent = await _api.CreateCategory(group, "Hobbies eleven");
        var item = await _api.CreateCategory(group, "paint eleven", parent);

        Assert.Equal("Paint Eleven", (await _api.Ok(Rename(item, "Paint Eleven"))).Str("name"));
    }

    [Fact]
    public async Task Group_names_are_not_counted()
    {
        var group = await _api.CreateGroup("Savings twelve");
        var category = await _api.Ok(Add(group, "Savings twelve"));
        Assert.Equal("Savings twelve", category.Str("name"));

        // A group may take a category's name too.
        var renamedGroup = await _api.Ok(_api.Patch($"/api/category-groups/{group}", new { name = "Savings twelve" }));
        Assert.Equal("Savings twelve", renamedGroup.Str("name"));
        await _api.CreateCategory(await _api.CreateGroup("Holidays twelve"), "Beach twelve");
        Assert.Equal("Beach twelve", (await _api.Ok(_api.Post("/api/category-groups", new { name = "Beach twelve" }))).Str("name"));
    }

    [Fact]
    public async Task Twins_already_stored_stay_and_can_still_be_moved_hidden_and_reprioritised()
    {
        var group = await _api.CreateGroup("Twins thirteen");
        var other = await _api.CreateGroup("Elsewhere thirteen");
        var holder = await _api.CreateCategory(other, "Holder thirteen");
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        await host.WithDbAsync(async db =>
        {
            db.Add(new Category { Id = first, GroupId = group, Name = "Twin thirteen", SortOrder = 1 });
            db.Add(new Category { Id = second, GroupId = group, Name = "twin THIRTEEN", SortOrder = 2 });
            await db.SaveChangesAsync();
        });

        await _api.Ok(_api.Patch($"/api/categories/{first}", new { isHidden = true }));
        await _api.Ok(_api.Patch($"/api/categories/{first}", new { priority = "critical", sortOrder = 5 }));
        await _api.Ok(_api.Patch($"/api/categories/{second}", new { parentId = holder }));
        await _api.Ok(_api.Patch($"/api/categories/{first}", new { groupId = other }));
        // Sending its own stored name back is no rename.
        await _api.Ok(Rename(first, "Twin thirteen"));

        Assert.Equal(2, await Named("Twin thirteen"));
    }

    [Fact]
    public async Task Renaming_a_twin_to_its_own_name_in_another_case_is_refused_while_the_other_twin_exists()
    {
        var group = await _api.CreateGroup("Twins fourteen");
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        await host.WithDbAsync(async db =>
        {
            db.Add(new Category { Id = first, GroupId = group, Name = "Pair fourteen", SortOrder = 1 });
            db.Add(new Category { Id = second, GroupId = group, Name = "Pair fourteen", SortOrder = 2 });
            await db.SaveChangesAsync();
        });

        var detail = await TestApi.Problem(await Rename(first, "PAIR FOURTEEN"), HttpStatusCode.Conflict);

        Assert.Equal(Taken("Pair fourteen", "Twins fourteen"), detail);
    }

    [Fact]
    public async Task A_person_adding_a_name_a_payment_category_has_is_refused()
    {
        var card = await _api.CreateAccount("Coral Card fifteen", group: "credit");
        await PaymentCategoryOf(card);
        var group = await _api.CreateGroup("Mine fifteen");

        var detail = await TestApi.Problem(await Add(group, "coral card fifteen"), HttpStatusCode.Conflict);

        Assert.Equal(Taken("Coral Card fifteen", PaymentCategories.CardGroupName), detail);
    }

    [Fact]
    public async Task A_person_renaming_a_payment_category_is_held_to_the_rule()
    {
        var group = await _api.CreateGroup("Mine sixteen");
        await _api.CreateCategory(group, "Taken sixteen");
        var loan = await _api.CreateAccount("Ute loan sixteen", group: "loan",
            loan: new { rateBasisPoints = 700, repaymentCents = 20000, frequency = "monthly", nextDue = "2026-12-01" });
        var payment = await PaymentCategoryOf(loan);

        var detail = await TestApi.Problem(await Rename(payment, "Taken sixteen"), HttpStatusCode.Conflict);
        Assert.Equal(Taken("Taken sixteen", "Mine sixteen"), detail);

        // A rename to a free name is still allowed, as it was.
        Assert.Equal("Ute repayments sixteen", (await _api.Ok(Rename(payment, "Ute repayments sixteen"))).Str("name"));
    }

    [Fact]
    public async Task A_card_or_loan_named_like_a_category_is_refused_naming_where_and_nothing_is_saved()
    {
        // Owner, 3 December 2026: a card's or loan's name is its payment category's, so it is held to the one-name rule.
        var group = await _api.CreateGroup("Mine seventeen");
        await _api.CreateCategory(group, "Opal seventeen");
        var accountsBefore = (await _api.Get("/api/accounts")).GetArrayLength();

        var card = await _api.Post("/api/accounts", new { name = "opal seventeen ", group = "credit", openingCents = 0, asAt = "2026-11-01" });
        Assert.Equal(Taken("Opal seventeen", "Mine seventeen"), await TestApi.Problem(card, HttpStatusCode.Conflict));
        var loan = await _api.Post("/api/accounts", new
        {
            name = "Opal seventeen", group = "loan", openingCents = 0, asAt = "2026-11-01",
            loan = new { rateBasisPoints = 700, repaymentCents = 20000, frequency = "monthly", nextDue = "2026-12-01" },
        });
        Assert.Equal(Taken("Opal seventeen", "Mine seventeen"), await TestApi.Problem(loan, HttpStatusCode.Conflict));

        Assert.Equal(1, await Named("Opal seventeen"));
        Assert.Equal(accountsBefore, (await _api.Get("/api/accounts")).GetArrayLength());
        // A cash or tracking account has no payment category, so its name is free.
        await _api.CreateAccount("Opal seventeen", group: "cash");
    }

    [Fact]
    public async Task Renaming_a_card_to_a_name_a_category_has_is_refused_and_its_own_name_in_another_case_is_allowed()
    {
        var group = await _api.CreateGroup("Mine eighteen");
        await _api.CreateCategory(group, "Jade eighteen");
        var card = await _api.CreateAccount("Ruby eighteen", group: "credit");

        var detail = await TestApi.Problem(await _api.Patch($"/api/accounts/{card}", new { name = "Jade eighteen" }), HttpStatusCode.Conflict);

        Assert.Equal(Taken("Jade eighteen", "Mine eighteen"), detail);
        Assert.Equal("Ruby eighteen", (await _api.Account(card)).Str("name"));
        Assert.Equal("Ruby eighteen", (await Category(await PaymentCategoryOf(card))).Str("name"));
        // Its own payment category does not count against it.
        await _api.Ok(_api.Patch($"/api/accounts/{card}", new { name = "RUBY eighteen" }));
        Assert.Equal("RUBY eighteen", (await Category(await PaymentCategoryOf(card))).Str("name"));
        // Nor does another card's name escape the rule.
        var other = await _api.CreateAccount("Garnet eighteen", group: "credit");
        Assert.Equal(Taken("RUBY eighteen", PaymentCategories.CardGroupName),
            await TestApi.Problem(await _api.Patch($"/api/accounts/{other}", new { name = "ruby eighteen" }), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task An_account_becoming_a_card_with_a_name_a_category_has_is_refused_and_a_cash_rename_is_not()
    {
        var group = await _api.CreateGroup("Mine eighteen b");
        await _api.CreateCategory(group, "Topaz eighteen");
        var cash = await _api.CreateAccount("Topaz eighteen", group: "cash");

        var detail = await TestApi.Problem(await _api.Patch($"/api/accounts/{cash}", new { group = "credit" }), HttpStatusCode.Conflict);

        Assert.Equal(Taken("Topaz eighteen", "Mine eighteen b"), detail);
        Assert.Equal("cash", (await _api.Account(cash)).Str("group"));
        var other = await _api.CreateAccount("Agate eighteen", group: "cash");
        await _api.Ok(_api.Patch($"/api/accounts/{other}", new { name = "Topaz eighteen" }));
    }

    [Fact]
    public async Task The_same_name_in_another_budget_is_allowed()
    {
        var group = await _api.CreateGroup("Here nineteen");
        await _api.CreateCategory(group, "Shared nineteen");
        var elsewhere = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, BudgetKit.Name("Names elsewhere")));

        var there = await elsewhere.Ok(elsewhere.Post("/api/categories", new { groupId = await elsewhere.CreateGroup("There nineteen"), name = "Shared nineteen" }));

        Assert.Equal("Shared nineteen", there.Str("name"));
    }

    [Fact]
    public async Task A_refused_add_saves_nothing()
    {
        var group = await _api.CreateGroup("Nothing twenty");
        await _api.CreateCategory(group, "Only twenty");
        var before = 0;
        await host.WithDbAsync(async db => before = await db.Set<Category>().CountAsync(c => c.GroupId == group));

        await TestApi.Problem(await Add(group, "ONLY twenty"), HttpStatusCode.Conflict);

        await host.WithDbAsync(async db => Assert.Equal(before, await db.Set<Category>().CountAsync(c => c.GroupId == group)));
    }
}

/// <summary>Imports and races need a database each.</summary>
public class CategoryNameOwnDatabaseTests
{
    [Fact]
    public async Task An_import_creates_categories_and_payment_categories_named_like_existing_ones_and_a_person_still_cannot_add_that_name()
    {
        // An import goes only into an empty budget, so the names clash on a re-run: the person adds categories here, and the
        // source then gains a category and a card of those names.
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        var mine = await app.Api.CreateGroup("Mine");
        await app.Api.CreateCategory(mine, "snacks");
        await app.Api.CreateCategory(mine, "Amex");
        app.X.Category(app.X.Groups.Single(g => g.Name == "Spending").Id!, "Snacks", id: "cat-snacks");
        app.X.Tx("acct-everyday", -700, "2026-11-15", payee: "Kiosk", categoryId: "cat-snacks", id: "tx-snacks");
        app.X.Account("Amex", "creditCard", id: "acct-amex");

        await app.ImportOk();

        var names = (await app.Api.Get("/api/categories")).EnumerateArray()
            .SelectMany(g => g.GetProperty("categories").EnumerateArray().Select(c => (Group: g.Str("name"), Name: c.Str("name"))))
            .ToList();
        Assert.Equal(2, names.Count(n => string.Equals(n.Name, "Snacks", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(names, n => n.Name == "Snacks" && n.Group == "Spending");
        Assert.Equal(2, names.Count(n => n.Name == "Amex"));
        Assert.Contains(names, n => n.Name == "Amex" && n.Group == PaymentCategories.CardGroupName);

        // The imported category's name is taken: a person adding it is refused.
        var fun = await TestApi.Problem(await app.Api.Post("/api/categories", new { groupId = mine, name = "FUN" }), HttpStatusCode.Conflict);
        Assert.Equal("There is already a category called Fun (in Spending). Names are used once.", fun);
    }

    [Fact]
    public async Task An_imported_card_named_like_a_category_here_is_accepted_because_the_importer_is_exempt_from_the_name_rule()
    {
        // A person may not give a card a category's name (owner, 3 December 2026); the importer still may.
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        var mine = await app.Api.CreateGroup("Mine");
        await app.Api.CreateCategory(mine, "Opal");
        app.X.Account("Opal", "creditCard", id: "acct-opal");

        await app.ImportOk();

        var card = (await app.Api.Get("/api/accounts")).EnumerateArray().Single(a => a.Str("name") == "Opal");
        Assert.Equal("credit", card.Str("group"));
        var named = (await app.Api.Get("/api/categories")).EnumerateArray()
            .SelectMany(g => g.GetProperty("categories").EnumerateArray()).Count(c => c.Str("name") == "Opal");
        Assert.Equal(2, named);
        Assert.StartsWith("There is already a category called Opal (in ",
            await TestApi.Problem(await app.Api.Post("/api/accounts", new { name = "opal", group = "credit", openingCents = 0, asAt = "2026-11-01" }), HttpStatusCode.Conflict));
    }

    [PostgresFact]
    public async Task Two_people_adding_one_name_at_once_save_one_and_answer_the_other_409()
    {
        // Each add reads the budget's categories and then inserts; only the serialisable transaction stops the add that
        // read before the other saved from saving a twin.
        using var app = new UndoApp();
        var group = await app.Api.CreateGroup("Race");
        HttpStatusCode? raced = null;
        app.Race.When = db => db.ChangeTracker.Entries<Category>().Any(e => e.State == EntityState.Added && e.Entity.Name == "Racing");
        app.Race.Race = async () => raced = (await app.Api.Post("/api/categories", new { groupId = group, name = "racing" })).StatusCode;

        var first = await app.Api.Post("/api/categories", new { groupId = group, name = "Racing" });

        Assert.True(app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, raced);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        var count = 0;
        await app.WithDbAsync(async db => count = (await db.Set<Category>().ToListAsync()).Count(c => c.Name.Equals("racing", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(1, count);
    }
}
