using System.Net;
using Budgeting.Api.Logging;

namespace Budgeting.Api.Tests.Infrastructure;

/// <summary>
/// A PATCH body that names a field twice is refused with the bind refusal's words, never answered with a 500 (security review
/// of 21 December 2026).
/// </summary>
public class PatchBodyTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    [Fact]
    public async Task A_field_sent_twice_is_a_400_in_the_bind_refusals_words()
    {
        var cash = await _api.CreateAccount("Pb Cash", openingCents: 1_000);
        var row = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -100, categoryId = await _api.Spending() })).Id();

        var response = await _api.Send(HttpMethod.Patch, $"/api/transactions/{row}", """{"memo":"one","memo":"two"}""");

        Assert.Equal(RequestLog.UnreadableDetail, await TestApi.Problem(response, HttpStatusCode.BadRequest));
    }
}
