using Budgeting.Api.Budget;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Data;

/// <summary>
/// A sqlite lock wait that runs out (busy, code 5, or locked, code 6) is a clash everywhere (docs/SPEC.md 4.33, "Several
/// connections at once"): bare, or wrapped by a save and by whatever caught it, as Postgres's 40001 is.
/// </summary>
public sealed class DatabaseBusyTests
{
    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public void A_bare_busy_or_locked_error_is_a_clash(int code) =>
        Assert.True(BudgetService.IsSerialisationClash(new SqliteException("busy", code)));

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public void A_busy_or_locked_error_wrapped_by_a_save_inside_another_exception_is_a_clash(int code)
    {
        var wrapped = new InvalidOperationException("outer", new DbUpdateException("save", new SqliteException("busy", code)));

        Assert.True(BudgetService.IsSerialisationClash(wrapped));
        Assert.True(BudgetService.IsDatabaseBusy(wrapped));
    }

    [Fact]
    public void A_constraint_failure_is_not_a_clash()
    {
        var constraint = new DbUpdateException("save", new SqliteException("constraint", 19));

        Assert.False(BudgetService.IsSerialisationClash(constraint));
        Assert.False(BudgetService.IsDatabaseBusy(constraint));
        Assert.False(BudgetService.IsSerialisationClash(new SqliteException("constraint", 19)));
    }
}
