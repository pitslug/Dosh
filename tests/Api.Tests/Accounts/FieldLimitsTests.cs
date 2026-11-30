using System.Net;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.Accounts;

public class FieldLimitsTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    [Fact]
    public async Task Too_long_memo_is_refused_naming_the_field_and_limit()
    {
        var account = await _api.CreateAccount("Long Memo Cash");
        var response = await _api.Post("/api/transactions", new { accountId = account, date = "2026-11-05", amountCents = -100, memo = new string('m', 1001) });

        var detail = await TestApi.Problem(response, HttpStatusCode.BadRequest);
        Assert.Contains("memo", detail);
        Assert.Contains("1000", detail);
    }

    [Fact]
    public async Task Too_long_import_id_refuses_the_batch()
    {
        var account = await _api.CreateAccount("Long Import Cash");
        var response = await _api.Post($"/api/ingest/accounts/{account}/transactions", new
        {
            source = "testbank",
            transactions = new[] { new { importId = new string('i', 301), date = "2026-11-05", amountCents = -100, payeeName = "Long Id Shop" } },
        });

        var detail = await TestApi.Problem(response, HttpStatusCode.BadRequest);
        Assert.Contains("importId", detail);
        Assert.Equal(0, (await _api.Transactions(account)).GetArrayLength());
    }

    [Fact]
    public async Task Too_long_payee_and_account_names_are_refused()
    {
        var account = await _api.CreateAccount("Long Payee Cash");
        var payee = await _api.Post("/api/transactions", new { accountId = account, date = "2026-11-05", amountCents = -100, payeeName = new string('p', 201) });
        Assert.Contains("payeeName", await TestApi.Problem(payee, HttpStatusCode.BadRequest));

        var name = await _api.Post("/api/accounts", new { name = new string('a', 201), group = "cash", openingCents = 0, asAt = "2026-11-01" });
        Assert.Contains("200", await TestApi.Problem(name, HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Limits_match_the_database_columns()
    {
        await host.WithDbAsync(db =>
        {
            int? Max<T>(string property) => db.Model.FindEntityType(typeof(T))!.FindProperty(property)!.GetMaxLength();
            Assert.Equal(FieldLimits.Name, Max<Account>(nameof(Account.Name)));
            Assert.Equal(FieldLimits.Name, Max<Category>(nameof(Category.Name)));
            Assert.Equal(FieldLimits.Name, Max<CategoryGroup>(nameof(CategoryGroup.Name)));
            Assert.Equal(FieldLimits.Name, Max<Payee>(nameof(Payee.Name)));
            Assert.Equal(FieldLimits.Name, Max<PayeeName>(nameof(PayeeName.Name)));
            Assert.Equal(FieldLimits.Name, Max<PayeeName>(nameof(PayeeName.NormalisedName)));
            Assert.Equal(FieldLimits.Memo, Max<Transaction>(nameof(Transaction.Memo)));
            Assert.Equal(FieldLimits.ImportId, Max<Transaction>(nameof(Transaction.ImportId)));
            Assert.Equal(FieldLimits.ImportId, Max<ImportTombstone>(nameof(ImportTombstone.ImportId)));
            return Task.CompletedTask;
        });
    }
}
