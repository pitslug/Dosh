using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// The one rule for which rows bulk <c>setCategory</c> leaves alone (<see cref="TransactionRules.SkipForBulkCategory"/>):
/// a transfer, a starting balance and a split, in that order, whatever their state. The bulk write counts its skips by it and
/// the All accounts read's <c>reconciledCount</c> counts the rows it reaches, so the two cannot drift apart.
/// </summary>
public class BulkCategorySkipTests
{
    public static TheoryData<string, bool, bool, bool, bool, BulkCategorySkip?> Cases => new()
    {
        // name, transfer, starting balance, has lines, reconciled, expected
        { "a plain row", false, false, false, false, null },
        { "a reconciled plain row", false, false, false, true, null },
        { "a transfer", true, false, false, false, BulkCategorySkip.Transfer },
        { "a reconciled transfer", true, false, false, true, BulkCategorySkip.Transfer },
        { "a starting balance", false, true, false, true, BulkCategorySkip.StartingBalance },
        { "a split", false, false, true, true, BulkCategorySkip.Split },
        { "a transfer that is also a starting balance counts as a transfer", true, true, false, false, BulkCategorySkip.Transfer },
        { "a starting balance with lines counts as a starting balance", false, true, true, false, BulkCategorySkip.StartingBalance },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Skips_transfers_starting_balances_and_splits_whatever_their_state(string name, bool transfer, bool start, bool lines, bool reconciled, BulkCategorySkip? expected)
    {
        var row = new Transaction
        {
            TransferAccountId = transfer ? Guid.NewGuid() : null,
            IsStartingBalance = start,
            State = reconciled ? TransactionState.Reconciled : TransactionState.Cleared,
        };
        Assert.True(expected == TransactionRules.SkipForBulkCategory(row, lines, isLone: false), name);
    }

    [Fact]
    public void Reaches_a_lone_leg_as_the_plain_row_it_is()
    {
        // Owner, 5 December 2026: a transfer leg whose other side is missing is skipped only for what a plain row would be.
        Assert.Null(TransactionRules.SkipForBulkCategory(new Transaction { TransferAccountId = Guid.NewGuid() }, hasLines: false, isLone: true));
        Assert.Equal(BulkCategorySkip.Split, TransactionRules.SkipForBulkCategory(new Transaction { TransferAccountId = Guid.NewGuid() }, hasLines: true, isLone: true));
    }
}
