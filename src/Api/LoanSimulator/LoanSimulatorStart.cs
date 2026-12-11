using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Budgeting.Engine.Loans;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.LoanSimulator;

/// <summary>
/// The start from a loan: its Simple inputs, and <c>missing</c> naming the boxes it could not fill (<c>rate</c>,
/// <c>repayment</c>, <c>offset</c>, in that order).
/// </summary>
public sealed record SimulationStart(SimulationInputsBody Inputs, IReadOnlyList<string> Missing);

/// <summary>
/// Starting from a loan (docs/SPEC.md 4.27, "Starting from a loan"): the Simple inputs from what the budget holds about one of
/// its loans, open or closed. Reads only; today comes from the injected clock.
/// </summary>
public sealed class LoanSimulatorStart(AppDbContext db, TimeProvider time, AccountService accounts)
{
    public const string NotALoanText = "Only a loan can be simulated.";
    public const string NothingOwingText = "This loan has nothing owing.";

    public async Task<SimulationStart> FromLoanAsync(Guid id)
    {
        // Through the budget filter: another budget's loan is not found, exactly as an unknown one.
        var account = await db.Set<Account>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == id)
            ?? throw ApiProblem.NotFound($"There is no account with id {id}.");
        if (account.Group != AccountGroup.Loan) throw ApiProblem.BadInput(NotALoanText);
        var today = time.Today();
        var missing = new List<string>();

        var owing = -await BalanceOnAsync(account.Id, today);
        if (owing <= 0) throw ApiProblem.BadInput(NothingOwingText);

        // The rate today: the latest in the history on or before today, none while no rate has started (the loan's own
        // read falls back to the earliest; the simulator does not). Every later rate is a change from the loan.
        var history = await db.Set<LoanRate>().AsNoTracking().Where(r => r.AccountId == account.Id).ToListAsync();
        var rate = history.Where(r => r.FromDate <= today).MaxBy(r => r.FromDate)?.RateBasisPoints;
        if (rate is null) missing.Add("rate");
        var changes = history.Where(r => r.FromDate > today).OrderBy(r => r.FromDate)
            .Select(r => (RateChangeBody?)new RateChangeBody(r.FromDate, r.RateBasisPoints, true)).ToList();

        // Loan details as the account read holds them, its next repayment included (docs/SPEC.md 4.8: the need by a date its
        // payment category shows, otherwise the date on its terms).
        var loan = (await accounts.GetAsync(account.Id)).Loan;
        var hasRepayment = loan is { RepaymentCents: > 0 };
        if (!hasRepayment) missing.Add("repayment");
        var frequency = hasRepayment ? Frequency(loan!.Frequency) : LoanSimulationFrequency.Monthly;
        DateOnly? first = loan?.NextDue is { } next && next > today && next <= OnePeriodAfter(today, frequency) ? next : null;

        long? offsetCents = null, offsetMonthly = null;
        var offset = loan?.OffsetAccountId is { } offsetId
            ? await db.Set<Account>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == offsetId)
            : null;
        if (offset is null || offset.IsClosed) missing.Add("offset");
        else
        {
            offsetCents = Math.Max(0, await BalanceOnAsync(offset.Id, today));
            offsetMonthly = await AverageMonthlyChangeAsync(offset.Id, today);
        }

        return new SimulationStart(new SimulationInputsBody
        {
            BalanceCents = owing,
            RateBasisPoints = rate,
            Frequency = frequency,
            StartDate = today,
            FirstRepayment = first,
            MinimumCents = hasRepayment ? loan!.RepaymentCents : null,
            OffsetCents = offsetCents,
            OffsetMonthlyCents = offsetMonthly,
            LumpSums = [],
            RateChanges = changes,
            Advanced = false,
        }, missing);
    }

    /// <summary>The account's balance from its rows dated on or before <paramref name="on"/>; a split counts once, through its parent.</summary>
    private async Task<long> BalanceOnAsync(Guid accountId, DateOnly on) =>
        await db.Set<Transaction>().Where(t => t.AccountId == accountId && t.SplitParentId == null && t.Date <= on).SumAsync(t => (long?)t.AmountCents) ?? 0;

    /// <summary>
    /// The account's average change a month over the last twelve whole months before today's month, leaving out starting
    /// balance rows (a bank feed's opening balance is one), rounded half away from zero. Only months the account was open for
    /// the whole of count, judged from its first row (fewer while it is younger); with no whole month it is zero.
    /// </summary>
    private async Task<long> AverageMonthlyChangeAsync(Guid accountId, DateOnly today)
    {
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        var from = thisMonth.AddMonths(-12);
        var rows = await db.Set<Transaction>().AsNoTracking()
            .Where(t => t.AccountId == accountId && t.SplitParentId == null)
            .Select(t => new { t.Date, t.AmountCents, t.IsStartingBalance })
            .ToListAsync();
        if (rows.Count == 0) return 0;
        var opened = rows.Min(r => r.Date);
        var firstWhole = opened.Day == 1 ? new DateOnly(opened.Year, opened.Month, 1) : new DateOnly(opened.Year, opened.Month, 1).AddMonths(1);
        if (firstWhole > from) from = firstWhole;
        var months = (thisMonth.Year - from.Year) * 12 + thisMonth.Month - from.Month;
        if (months <= 0) return 0;
        var sum = rows.Where(r => !r.IsStartingBalance && r.Date >= from && r.Date < thisMonth).Sum(r => r.AmountCents);
        return RoundedQuotient(sum, months);
    }

    /// <summary><paramref name="sum"/> / <paramref name="count"/>, rounded half away from zero, in integers.</summary>
    internal static long RoundedQuotient(long sum, int count)
    {
        var quotient = Math.DivRem(sum, count, out var remainder);
        if (Math.Abs(remainder) * 2 >= count) quotient += Math.Sign(sum);
        return quotient;
    }

    private static LoanSimulationFrequency Frequency(LoanFrequency frequency) => frequency switch
    {
        LoanFrequency.Weekly => LoanSimulationFrequency.Weekly,
        LoanFrequency.Fortnightly => LoanSimulationFrequency.Fortnightly,
        _ => LoanSimulationFrequency.Monthly,
    };

    /// <summary>One period after a date, as the engine counts repayment dates: 7 or 14 days, or a calendar month keeping the day.</summary>
    private static DateOnly OnePeriodAfter(DateOnly date, LoanSimulationFrequency frequency) => frequency switch
    {
        LoanSimulationFrequency.Weekly => date.AddDays(7),
        LoanSimulationFrequency.Fortnightly => date.AddDays(14),
        _ => date.AddMonths(1),
    };
}
