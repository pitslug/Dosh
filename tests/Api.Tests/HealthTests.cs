using System.Net;

namespace Budgeting.Api.Tests;

public class HealthTests
{
    [Fact]
    public async Task Health_is_reachable_without_signing_in()
    {
        await using var host = new TestHost { UseTestAuth = false };
        var response = await host.CreateClient().GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_api_path_is_not_found()
    {
        await using var host = new TestHost();
        var response = await host.CreateClient().GetAsync("/api/nope");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task State_changing_call_without_the_guard_header_is_rejected()
    {
        await using var host = new TestHost();
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Remove("X-Requested-With");
        var response = await client.PostAsync("/api/anything", null);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
