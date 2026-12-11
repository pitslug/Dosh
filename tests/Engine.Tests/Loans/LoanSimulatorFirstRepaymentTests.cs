using Budgeting.Engine.Loans;

namespace Budgeting.Engine.Tests.Loans;

/// <summary>
/// The latest a first repayment may be (SPEC 4.27, "The inputs"): one period after the start, the one rule the check and the
/// API's start from a loan both read.
/// </summary>
public class LoanSimulatorFirstRepaymentTests
{
    [Theory]
    [InlineData(LoanSimulationFrequency.Weekly, "2026-12-12", "2026-12-19")]
    [InlineData(LoanSimulationFrequency.Fortnightly, "2026-12-12", "2026-12-26")]
    [InlineData(LoanSimulationFrequency.Monthly, "2026-12-12", "2027-01-12")]
    [InlineData(LoanSimulationFrequency.Monthly, "2027-01-31", "2027-02-28")]
    public void The_latest_first_repayment_is_one_period_after_the_start(LoanSimulationFrequency frequency, string start, string latest) =>
        Assert.Equal(DateOnly.Parse(latest), LoanSimulator.LatestFirstRepayment(DateOnly.Parse(start), frequency));

    [Fact]
    public void The_check_accepts_the_latest_first_repayment_and_refuses_a_day_later()
    {
        var inputs = Sim.Monthly(12_000_000, 600, 120);
        var latest = LoanSimulator.LatestFirstRepayment(inputs.StartDate, inputs.Frequency);

        Assert.Null(LoanSimulator.Check(inputs with { FirstRepayment = latest }));
        Assert.NotNull(LoanSimulator.Check(inputs with { FirstRepayment = latest.AddDays(1) }));
    }
}
