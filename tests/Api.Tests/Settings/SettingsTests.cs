using System.Net;

namespace Budgeting.Api.Tests.Settings;

public class SettingsTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    [Fact]
    public async Task Week_count_weekday_defaults_to_friday_and_can_be_changed()
    {
        Assert.Equal("friday", (await _api.Get("/api/settings")).Str("weekCountWeekday"));

        var saved = await _api.Ok(_api.Put("/api/settings", new { weekCountWeekday = "thursday" }));
        Assert.Equal("thursday", saved.Str("weekCountWeekday"));
        Assert.Equal("thursday", (await _api.Get("/api/settings")).Str("weekCountWeekday"));
    }

    [Fact]
    public async Task Missing_weekday_is_a_bad_request()
    {
        await TestApi.Problem(await _api.Put("/api/settings", new { }), HttpStatusCode.BadRequest);
    }
}
