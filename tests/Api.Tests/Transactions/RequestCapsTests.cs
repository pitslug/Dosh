using System.Net;
using System.Text.Json;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// The caps on a write's size (docs/SPEC.md 4.4, 4.5; security review of 21 December 2026): a split of at most 200 lines, a
/// bulk action of at most 5,000 ids (past that a bulk delete wrote tombstones and recorded no undo step), an ingest batch of at
/// most 20,000 rows, as a bank file; and a null where a row belongs is a 400, never a 500. Names and figures are invented.
/// </summary>
public class RequestCapsTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static string CodeOf(string body) =>
        JsonDocument.Parse(body).RootElement.TryGetProperty("code", out var code) ? code.GetString()! : "";

    [Fact]
    public async Task A_split_of_more_than_200_lines_is_refused_and_one_of_200_is_saved()
    {
        var cash = await _api.CreateAccount("Rc Split Cash", openingCents: 100_000);
        var food = await _api.Spending();
        object Lines(int n) => Enumerable.Range(0, n).Select(_ => new { categoryId = food, amountCents = -1 }).ToArray();

        Assert.Equal("A split can have at most 200 lines.", await TestApi.Problem(
            await _api.Post("/api/transactions", new { accountId = cash, date = "2026-11-10", amountCents = -201, splits = Lines(201) }), HttpStatusCode.BadRequest));
        var saved = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -200, splits = Lines(200) })).Id();
        Assert.Equal("A split can have at most 200 lines.", await TestApi.Problem(
            await _api.Patch($"/api/transactions/{saved}", new { amountCents = -201, splits = Lines(201) }), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task A_null_split_line_is_a_400()
    {
        var cash = await _api.CreateAccount("Rc Null Line Cash", openingCents: 100_000);
        var response = await _api.Send(HttpMethod.Post, "/api/transactions",
            $$"""{"accountId":"{{cash}}","date":"2026-11-10","amountCents":-1,"splits":[null]}""");
        Assert.Equal("A split line is empty.", await TestApi.Problem(response, HttpStatusCode.BadRequest));
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("clear")]
    public async Task A_bulk_action_naming_more_than_5000_ids_is_refused(string action)
    {
        var ids = Enumerable.Range(0, 5001).Select(_ => Guid.NewGuid()).ToArray();
        var response = await _api.Post("/api/transactions/bulk", new { ids, action });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal("bulk_too_many", CodeOf(body));
        Assert.Contains("5,001 transactions were sent, more than the 5,000 that can be changed at once.", body);
    }

    [Fact]
    public async Task An_ingest_batch_of_more_than_20000_rows_is_refused_and_nothing_lands()
    {
        var cash = await _api.CreateAccount("Rc Ingest Cash", openingCents: 0);
        var rows = Enumerable.Range(0, 20_001).Select(i => new { importId = $"rc:{i}", date = "2026-11-10", amountCents = -1 }).ToArray();

        Assert.Equal("A batch can have at most 20,000 transactions. Nothing was imported.", await TestApi.Problem(
            await _api.Post($"/api/ingest/accounts/{cash}/transactions", new { source = "testbank", transactions = rows }), HttpStatusCode.BadRequest));
        Assert.Equal(0, (await _api.Account(cash)).Cents("balanceCents"));
    }

    [Fact]
    public async Task A_null_ingest_row_is_a_400()
    {
        var cash = await _api.CreateAccount("Rc Null Row Cash", openingCents: 0);
        var response = await _api.Send(HttpMethod.Post, $"/api/ingest/accounts/{cash}/transactions", """{"transactions":[null]}""");
        Assert.Equal("Transaction 1 is empty. Nothing was imported.", await TestApi.Problem(response, HttpStatusCode.BadRequest));
    }
}
