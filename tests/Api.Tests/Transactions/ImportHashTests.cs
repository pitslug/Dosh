using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// <see cref="ImportHashing"/> (SPEC 4.11): a row is "untouched here" while its own fields hash to what the import last
/// wrote. Anything a person can change about the row changes the hash; what the app does by itself does not.
/// </summary>
public class ImportHashTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Groceries = Guid.NewGuid();
    private static readonly Guid Fuel = Guid.NewGuid();

    private static Transaction Row() => new()
    {
        AccountId = Account,
        Date = new DateOnly(2026, 11, 10),
        AmountCents = -4200,
        CategoryId = Groceries,
        Memo = "Weekly shop",
        State = TransactionState.Cleared,
        ImportId = "src:hash",
        PayeeId = CornerStore,
        CreatedAt = new DateTimeOffset(2026, 11, 10, 8, 0, 0, TimeSpan.Zero),
    };

    private static Transaction Line(Guid category, long amount, string memo = "") =>
        new() { AccountId = Account, CategoryId = category, AmountCents = amount, Memo = memo };

    private static readonly Guid CornerStore = Guid.NewGuid();

    private static string Hash(Transaction row, params Transaction[] lines) => ImportHashing.Compute(row, lines);

    private static Transaction Row(Guid? payeeId)
    {
        var row = Row();
        row.PayeeId = payeeId;
        return row;
    }

    [Fact]
    public void The_hash_is_lower_case_hex_of_the_stored_length()
    {
        var hash = Hash(Row());
        Assert.Equal(ImportHashing.Length, hash.Length);
        Assert.Matches("^[0-9a-f]+$", hash);
    }

    [Fact]
    public void A_bill_link_the_revision_approval_and_generated_ids_leave_a_row_untouched()
    {
        var original = Hash(Row());
        var linked = Row();
        linked.ScheduledItemId = Guid.NewGuid();
        linked.ScheduledDate = new DateOnly(2026, 11, 12);
        linked.Revision = 7;
        linked.NeedsApproval = true;
        linked.Id = Guid.NewGuid();
        linked.TransferPairId = Guid.NewGuid();
        linked.CreatedAt = DateTimeOffset.UnixEpoch;
        linked.ImportHash = "anything";

        Assert.Equal(original, Hash(linked));
    }

    /// <summary>SPEC 4.12: the payee is covered by its id, so renaming a payee changes no hash and pointing at another one does.</summary>
    [Fact]
    public void The_payee_is_compared_by_its_id()
    {
        Assert.Equal(Hash(Row(CornerStore)), Hash(Row(CornerStore)));
        Assert.NotEqual(Hash(Row(CornerStore)), Hash(Row(Guid.NewGuid())));
        Assert.NotEqual(Hash(Row(CornerStore)), Hash(Row(null)));
    }

    [Fact]
    public void Each_of_the_rows_own_fields_changes_the_hash()
    {
        var original = Hash(Row());
        var edits = new List<Action<Transaction>>
        {
            t => t.Date = t.Date.AddDays(1),
            t => t.AmountCents -= 1,
            t => t.PayeeId = Guid.NewGuid(),
            t => t.CategoryId = Fuel,
            t => t.CategoryId = null,
            t => { t.CategoryId = null; t.IsIncome = true; },
            t => t.Memo = "Weekly shop!",
            t => t.State = TransactionState.Reconciled,
            t => t.State = TransactionState.Uncleared,
            t => t.TransferAccountId = Guid.NewGuid(),
        };
        var hashes = edits.Select(edit =>
        {
            var row = Row();
            edit(row);
            return Hash(row);
        }).ToList();

        Assert.All(hashes, h => Assert.NotEqual(original, h));
        Assert.Equal(hashes.Count, hashes.Distinct().Count());
    }

    [Fact]
    public void Split_lines_count_by_content_not_by_order_or_id()
    {
        var parent = Row();
        parent.CategoryId = null;
        var asWritten = Hash(parent, Line(Groceries, -3000, "Bread"), Line(Fuel, -1200));
        Assert.Equal(asWritten, Hash(parent, Line(Fuel, -1200), Line(Groceries, -3000, "Bread")));

        Assert.NotEqual(asWritten, Hash(parent, Line(Groceries, -3001, "Bread"), Line(Fuel, -1199)));
        Assert.NotEqual(asWritten, Hash(parent, Line(Fuel, -3000, "Bread"), Line(Groceries, -1200)));
        Assert.NotEqual(asWritten, Hash(parent, Line(Groceries, -3000, "Rolls"), Line(Fuel, -1200)));
        Assert.NotEqual(asWritten, Hash(parent, Line(Groceries, -3000, "Bread"), Line(Fuel, -1200), Line(Fuel, 0)));
        Assert.NotEqual(asWritten, Hash(parent));
    }

    [Fact]
    public void A_memo_cannot_be_crafted_to_look_like_another_field()
    {
        var a = Row();
        a.Memo = "x|1:y";
        var b = Row();
        b.Memo = "x";
        Assert.NotEqual(Hash(a), Hash(b));
    }
}
