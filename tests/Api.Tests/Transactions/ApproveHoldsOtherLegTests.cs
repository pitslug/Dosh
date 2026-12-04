using System.Net;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Ingest.ImportKit;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// Approving or ticking the loan leg of a transfer between cash and a loan rests on the cash leg's category, which is the
/// other leg's (docs/SPEC.md 2.4, "a transfer's category sits on its cash leg"). The write holds that leg at the revision it
/// read, so a change landing on it between the read and the save fails the write. The race is interleaved by hand: the
/// other writer is an undo that takes the cash leg's category away, which is allowed while the loan leg still waits. Each
/// test has its own database. All names and figures are invented.
/// </summary>
public sealed class ApproveHoldsOtherLegTests : IDisposable
{
    private readonly UndoApp _app = new();
    private TestApi Api => _app.Api;

    public void Dispose() => _app.Dispose();

    /// <summary>
    /// A repayment imported waiting on both legs, with the cash leg then given the loan's payment category by hand (the one
    /// category a loan payment takes, owner 4 December 2026) without approving it; returns the loan leg, the cash leg and the
    /// step that categorised it.
    /// </summary>
    private async Task<(Guid LoanLeg, Guid CashLeg, Guid Step)> RepaymentAsync()
    {
        var (cash, _) = await _app.HouseholdAsync();
        var loan = await Api.CreateAccount("Car loan", group: "loan", openingCents: -1500000,
            loan: new { rateBasisPoints = 700, repaymentCents = 40000, frequency = "monthly", nextDue = "2026-12-01" });
        var added = await AddAsync(_app.Services,
            Transfer(cash, "bank:hold-out", loan, "bank:hold-in", -40000, state: TransactionState.Uncleared) with { NeedsApproval = true });
        var cashLeg = added.TransactionId!.Value;
        var payment = (await Api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        var step = UndoApp.StepOf(await Api.Ok(Api.Patch($"/api/transactions/{cashLeg}", new { categoryId = payment })));
        return (added.OtherTransactionId!.Value, cashLeg, step);
    }

    /// <summary>
    /// A transfer to a tracking account imported waiting on both legs, the cash leg then categorised by hand without approving
    /// it; returns the tracking leg, the cash leg and the step. A tracking transfer's category is chosen, so approval rests on
    /// the other leg's category as a loan payment's did before 4 December 2026 (review A5).
    /// </summary>
    private async Task<(Guid TrackingLeg, Guid CashLeg, Guid Step)> TrackingTransferAsync()
    {
        var (cash, food) = await _app.HouseholdAsync();
        var super = await Api.CreateAccount("Super", group: "tracking", openingCents: 1500000, trackingKind: "super");
        var added = await AddAsync(_app.Services,
            Transfer(cash, "bank:hold-super-out", super, "bank:hold-super-in", -40000, state: TransactionState.Uncleared) with { NeedsApproval = true });
        var cashLeg = added.TransactionId!.Value;
        var step = UndoApp.StepOf(await Api.Ok(Api.Patch($"/api/transactions/{cashLeg}", new { categoryId = food })));
        return (added.OtherTransactionId!.Value, cashLeg, step);
    }

    [Fact]
    public async Task Saving_a_tracking_leg_to_approve_it_fails_when_the_cash_legs_category_is_taken_away_before_it_saves()
    {
        var (trackingLeg, cashLeg, step) = await TrackingTransferAsync();
        HttpStatusCode? raced = null;
        UndoAtTheLoanLegsSave(trackingLeg, step, s => raced = s);

        var response = await Api.Patch($"/api/transactions/{trackingLeg}", new { approveIfReady = true });

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, raced);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        await AssertTheLoanLegStillWaitsAndTheCashLegHasNoCategoryAsync(trackingLeg, cashLeg);
    }

    [Fact]
    public async Task Ticking_a_tracking_leg_fails_when_the_cash_legs_category_is_taken_away_before_it_saves()
    {
        var (trackingLeg, cashLeg, step) = await TrackingTransferAsync();
        HttpStatusCode? raced = null;
        UndoAtTheLoanLegsSave(trackingLeg, step, s => raced = s);

        var response = await Api.Post("/api/transactions/bulk", new { action = "clear", ids = new[] { trackingLeg } });

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, raced);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        await AssertTheLoanLegStillWaitsAndTheCashLegHasNoCategoryAsync(trackingLeg, cashLeg);
    }

    /// <summary>Races the undo of the categorising step at the first save that changes the loan leg's state.</summary>
    private void UndoAtTheLoanLegsSave(Guid loanLeg, Guid step, Action<HttpStatusCode> raced)
    {
        _app.Race.When = db => db.ChangeTracker.Entries<Transaction>()
            .Any(e => e.Entity.Id == loanLeg && e.State == EntityState.Modified && e.Property(t => t.State).IsModified);
        _app.Race.Race = async () => raced((await _app.UndoResponse(step)).StatusCode);
    }

    private async Task AssertTheLoanLegStillWaitsAndTheCashLegHasNoCategoryAsync(Guid loanLeg, Guid cashLeg)
    {
        var loanRow = (await _app.RowAsync(loanLeg))!;
        Assert.Equal((TransactionState.Uncleared, true), (loanRow.State, loanRow.NeedsApproval));
        Assert.Null((await _app.RowAsync(cashLeg))!.CategoryId);
    }

    [Fact]
    public async Task Saving_the_loan_leg_to_approve_it_fails_when_the_cash_legs_category_is_taken_away_before_it_saves()
    {
        var (loanLeg, cashLeg, step) = await RepaymentAsync();
        HttpStatusCode? raced = null;
        UndoAtTheLoanLegsSave(loanLeg, step, s => raced = s);

        var response = await Api.Patch($"/api/transactions/{loanLeg}", new { approveIfReady = true });

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, raced);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        await AssertTheLoanLegStillWaitsAndTheCashLegHasNoCategoryAsync(loanLeg, cashLeg);
    }

    [Fact]
    public async Task Ticking_the_loan_leg_fails_when_the_cash_legs_category_is_taken_away_before_it_saves()
    {
        var (loanLeg, cashLeg, step) = await RepaymentAsync();
        HttpStatusCode? raced = null;
        UndoAtTheLoanLegsSave(loanLeg, step, s => raced = s);

        var response = await Api.Post("/api/transactions/bulk", new { action = "clear", ids = new[] { loanLeg } });

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, raced);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        await AssertTheLoanLegStillWaitsAndTheCashLegHasNoCategoryAsync(loanLeg, cashLeg);
    }

    [Fact]
    public async Task Approving_the_loan_leg_with_nothing_racing_it_leaves_the_cash_legs_revision_as_it_was()
    {
        var (loanLeg, cashLeg, _) = await RepaymentAsync();
        var before = (await _app.RowAsync(cashLeg))!.Revision;

        await Api.Ok(Api.Patch($"/api/transactions/{loanLeg}", new { approveIfReady = true }));

        Assert.Equal((TransactionState.Cleared, false), ((await _app.RowAsync(loanLeg))!.State, (await _app.RowAsync(loanLeg))!.NeedsApproval));
        Assert.Equal(before, (await _app.RowAsync(cashLeg))!.Revision);
    }
}
