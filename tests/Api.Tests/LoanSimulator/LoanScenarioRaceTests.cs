using System.Net;
using System.Text.Json.Nodes;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Ingest;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Budgeting.Api.Tests.LoanSimulator.LoanSimKit;
using Scenario = Budgeting.Api.LoanSimulator.LoanScenario;

namespace Budgeting.Api.Tests.LoanSimulator;

/// <summary>
/// Scenario writes racing each other (docs/SPEC.md 4.27, "Scenarios"), interleaved by hand: the other request runs to the end
/// at the moment the first starts to save. A clash is a 409 with its own code, never a 500. A save is serialisable, and the test
/// host's sqlite shares one connection, so two saves inside one another run on Postgres only (CI).
/// </summary>
public class LoanScenarioRaceTests
{
    private sealed class App : IDisposable
    {
        public TestHost Host { get; } = new();
        public RaceBeforeSave Race { get; } = new();
        public TestApi Api { get; }

        public App(params IInterceptor[] more)
        {
            Host.Interceptors.Add(Race);
            Host.Interceptors.AddRange(more);
            Api = new TestApi(Host.CreateClient());
        }

        public void Dispose() => Host.Dispose();
    }

    private static JsonObject Body(string name) => new() { ["name"] = name, ["inputs"] = Small() };

    private static Task<HttpResponseMessage> Post(TestApi api, string name) => Send(api, HttpMethod.Post, "/api/loan-scenarios", Body(name));

    private static bool Saving(DbContext db, string name, EntityState state) =>
        db.ChangeTracker.Entries<Scenario>().Any(e => e.State == state && e.Entity.Name == name);

    private static async Task<List<string>> NamesAsync(App app)
    {
        var names = new List<string>();
        await app.Host.WithDbAsync(async db => names = await db.Set<Scenario>().Select(s => s.Name).ToListAsync());
        return names;
    }

    [Fact]
    public async Task A_rename_racing_a_new_scenario_of_that_name_in_another_case_is_409_scenario_name_taken()
    {
        // The rename's check passes; the new scenario lands before the rename saves; the name index refuses the rename.
        using var app = new App();
        var id = (await app.Api.Ok(Post(app.Api, "Investment"))).Id();
        HttpStatusCode? raced = null;
        app.Race.When = db => Saving(db, "Holiday", EntityState.Modified);
        app.Race.Race = async () => raced = (await Post(app.Api, "HOLIDAY")).StatusCode;

        var renamed = await Send(app.Api, HttpMethod.Put, $"/api/loan-scenarios/{id}", new JsonObject
        {
            ["name"] = "Holiday", ["revision"] = 0, ["inputs"] = Small(),
        });

        Assert.True(app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, raced);
        Assert.Equal("There is already a scenario called Holiday.", await Refusal(renamed, HttpStatusCode.Conflict, "scenario_name_taken"));
        Assert.Equal(["HOLIDAY", "Investment"], (await NamesAsync(app)).Order().ToArray());
    }

    [Fact]
    public async Task A_replace_racing_another_replace_is_409_scenario_changed()
    {
        using var app = new App();
        var id = (await app.Api.Ok(Post(app.Api, "Shared"))).Id();
        HttpStatusCode? raced = null;
        app.Race.When = db => Saving(db, "Mine", EntityState.Modified);
        app.Race.Race = async () => raced = (await Send(app.Api, HttpMethod.Put, $"/api/loan-scenarios/{id}",
            new JsonObject { ["name"] = "Theirs", ["revision"] = 0, ["inputs"] = Small() })).StatusCode;

        var mine = await Send(app.Api, HttpMethod.Put, $"/api/loan-scenarios/{id}", new JsonObject { ["name"] = "Mine", ["revision"] = 0, ["inputs"] = Small() });

        Assert.Equal(HttpStatusCode.OK, raced);
        Assert.Equal("This scenario was changed elsewhere. Open it again, or save yours as a new scenario.",
            await Refusal(mine, HttpStatusCode.Conflict, "scenario_changed"));
        Assert.Equal(["Theirs"], await NamesAsync(app));
    }

    [PostgresFact]
    public async Task Two_new_scenarios_named_alike_at_once_save_one_and_answer_the_other_scenario_name_taken()
    {
        using var app = new App();
        HttpStatusCode? raced = null;
        app.Race.When = db => Saving(db, "Beach house", EntityState.Added);
        app.Race.Race = async () => raced = (await Post(app.Api, "BEACH HOUSE")).StatusCode;

        var first = await Post(app.Api, "Beach house");

        Assert.True(app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, raced);
        Assert.Equal("There is already a scenario called Beach house.", await Refusal(first, HttpStatusCode.Conflict, "scenario_name_taken"));
        Assert.Equal(["BEACH HOUSE"], await NamesAsync(app));
    }

    /// <summary>Runs a new scenario of its own, named in turn, each time the watched one starts to save, up to a number of times.</summary>
    private sealed class SaveEachTime(string watched, int times, Func<string, Task> other) : SaveChangesInterceptor
    {
        public int Ran { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Ran < times && eventData.Context is { } db && Saving(db, watched, EntityState.Added))
            {
                Ran++;
                await other($"Other {Ran}");
            }
            return result;
        }
    }

    [PostgresFact]
    public async Task A_save_that_clashes_once_is_tried_again_and_saves()
    {
        var statuses = new List<HttpStatusCode>();
        TestApi? api = null;
        var race = new SaveEachTime("Retried", 1, async name => statuses.Add((await Post(api!, name)).StatusCode));
        using var app = new App(race);
        api = app.Api;

        await app.Api.Ok(Post(app.Api, "Retried"));

        Assert.Equal([HttpStatusCode.OK], statuses);
        Assert.Equal(["Other 1", "Retried"], (await NamesAsync(app)).Order().ToArray());
    }

    [PostgresFact]
    public async Task A_save_that_clashes_twice_is_409_scenario_busy_and_saves_nothing()
    {
        var statuses = new List<HttpStatusCode>();
        TestApi? api = null;
        var race = new SaveEachTime("Busy", 2, async name => statuses.Add((await Post(api!, name)).StatusCode));
        using var app = new App(race);
        api = app.Api;

        var busy = await Post(app.Api, "Busy");

        Assert.Equal(2, race.Ran);
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK], statuses);
        Assert.Equal("Another scenario was being saved at the same moment. Save again.", await Refusal(busy, HttpStatusCode.Conflict, "scenario_busy"));
        Assert.Equal(["Other 1", "Other 2"], (await NamesAsync(app)).Order().ToArray());
    }
}
