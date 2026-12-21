using Budgeting.Api.Accounts;
using Budgeting.Api.Ingest;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// The one loop that puts bank rows through the fed path (a pull, Link, Move the start date, a bank file import): each row in
/// turn through <see cref="IngestService.AddFedAsync"/>, its creation time <paramref name="createdAt"/> plus its place in
/// microseconds (from <paramref name="firstOrder"/>), so rows of one write keep their order. Nothing is saved here.
/// </summary>
internal static class FedRowsAdding
{
    public static async Task AddAllAsync(IngestService ingest, Account account, IEnumerable<FeedRow> rows, DateTimeOffset createdAt, int firstOrder,
        FedLookups known, Action<FeedRow, IngestStatus> added)
    {
        var order = firstOrder;
        foreach (var row in rows) added(row, await ingest.AddFedAsync(account, row, createdAt.AddMicroseconds(order++), known));
    }

    /// <summary>Counts one row's status where a pull's counts keep it.</summary>
    public static void Count(this PullCounts counts, IngestStatus status)
    {
        switch (status)
        {
            case IngestStatus.Created: counts.Created++; break;
            case IngestStatus.Duplicate: counts.AlreadyIn++; break;
            case IngestStatus.PreviouslyDeleted: counts.PreviouslyDeleted++; break;
            case IngestStatus.Matched: counts.Matched++; break;
            case IngestStatus.FromFile: counts.FromFile++; break;
        }
    }
}
