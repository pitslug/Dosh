using System.Data.Common;
using Budgeting.Api.Budget;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// The serialisable transaction around allocation writes must answer a database clash with a 409 wherever the clash
/// surfaces. On Postgres a clash raised by a save arrives wrapped twice; a bare check let it through as a 500.
/// </summary>
public class SerialisationClashTests
{
    private sealed class FakeDbException(string state) : DbException("refused")
    {
        public override string SqlState => state;
    }

    [Fact]
    public void A_clash_from_the_commit_is_recognised()
    {
        Assert.True(BudgetService.IsSerialisationClash(new FakeDbException("40001")));
    }

    [Fact]
    public void A_clash_from_a_save_wrapped_by_the_provider_and_ef_is_recognised()
    {
        var wrapped = new InvalidOperationException("likely transient",
            new DbUpdateException("saving failed", new FakeDbException("40001")));

        Assert.True(BudgetService.IsSerialisationClash(wrapped));
    }

    [Fact]
    public void Any_other_database_failure_is_not_a_clash()
    {
        Assert.False(BudgetService.IsSerialisationClash(new DbUpdateException("saving failed", new FakeDbException("23505"))));
        Assert.False(BudgetService.IsSerialisationClash(new InvalidOperationException("something else")));
        Assert.False(BudgetService.IsSerialisationClash(null));
    }
}
