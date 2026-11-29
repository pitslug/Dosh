namespace Budgeting.Api.Tests.Payees;

public class PayeesTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    [Fact]
    public async Task Search_puts_prefix_matches_first()
    {
        var account = await _api.CreateAccount("Payee Search Cash");
        foreach (var name in new[] { "Big Wombat Hardware", "Wombat Bakery", "Wombat Arcade" })
            await _api.CreateTransaction(new { accountId = account, date = "2026-11-01", amountCents = -100, payeeName = name, categoryId = await _api.Spending() });

        var names = (await _api.Get("/api/payees?query=wom")).EnumerateArray().Select(p => p.Str("name")).ToList();

        Assert.Equal(new[] { "Wombat Arcade", "Wombat Bakery", "Big Wombat Hardware" }, names);
    }

    [Fact]
    public async Task Payee_names_are_unique_ignoring_case_and_spacing()
    {
        var account = await _api.CreateAccount("Payee Unique Cash");
        await _api.CreateTransaction(new { accountId = account, date = "2026-11-01", amountCents = -100, payeeName = "Platypus Pantry", categoryId = await _api.Spending() });
        await _api.CreateTransaction(new { accountId = account, date = "2026-11-02", amountCents = -100, payeeName = "PLATYPUS  pantry", categoryId = await _api.Spending() });

        Assert.Single((await _api.Get("/api/payees?query=platypus")).EnumerateArray());
    }
}
