using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Reports;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// What the accounts read costs as a loan's history grows (docs/SPEC.md 4.2, <c>owingTodayCents</c>): the same database reads for
/// a loan with 3 rows as for one with 300, and its amount owing today is one grouped sum per loan, never a row per day. Today is
/// 10 December 2026. All names and figures are invented.
/// </summary>
public class AccountsReadCostTests
{
    private static async Task<(int Reads, List<string> Commands)> ReadsForLoanWithRowsAsync(int rows)
    {
        var counter = new ReportReadCostTests.CommandCounter();
        using var app = new FixedDateApp("2026-12-10", counter);
        var loan = await app.Api.CreateAccount("Mortgage", group: "loan", openingCents: -40_000_000, asAt: "2019-01-01",
            loan: new { rateBasisPoints = 600, repaymentCents = 200_000, frequency = "monthly", nextDue = "2027-01-28" });
        var day = new DateOnly(2019, 1, 2);
        for (var i = 0; i < rows; i++)
            await app.Api.CreateTransaction(new { accountId = loan, date = day.AddDays(i * 7).ToString("yyyy-MM-dd"), amountCents = 1_000 });
        await app.Api.Get("/api/accounts");

        counter.Counting = true;
        var accounts = await app.Api.Get("/api/accounts");
        counter.Counting = false;
        Assert.Equal(40_000_000 - rows * 1_000L, accounts.EnumerateArray().Single(a => a.Id() == loan).Cents("owingTodayCents"));
        return (counter.Count, counter.Commands);
    }

    [Fact]
    public async Task The_accounts_reads_do_not_grow_with_a_loans_history_and_owing_today_is_one_sum_per_loan()
    {
        var few = await ReadsForLoanWithRowsAsync(3);
        var many = await ReadsForLoanWithRowsAsync(300);

        Assert.Equal(few.Reads, many.Reads);
        // Owing today sums in SQL per loan: no read groups a loan's rows by day.
        Assert.DoesNotContain(many.Commands, c => System.Text.RegularExpressions.Regex.IsMatch(c, "GROUP BY[^\\n]*\"Date\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }
}
