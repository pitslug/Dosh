using System.Collections.Concurrent;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// The in-process lock per connection (docs/SPEC.md 4.18 "Pulling"): pulls of one connection never overlap. A singleton.
/// Across processes the connection's <see cref="BankConnection.Revision"/> settles it: every token or state write carries
/// the revision read, and a clash ends that pull.
/// </summary>
public sealed class BankFeedLocks
{
    private readonly ConcurrentDictionary<Guid, Holder> _held = new();

    /// <summary>Takes the connection's lock, or answers false when a pull of it holds it now. Dispose the release to let it go.</summary>
    public bool TryEnter(Guid connectionId, out IDisposable release)
    {
        var holder = new Holder(this, connectionId);
        if (_held.TryAdd(connectionId, holder))
        {
            release = holder;
            return true;
        }
        release = Holder.None;
        return false;
    }

    private sealed class Holder(BankFeedLocks? owner, Guid connectionId) : IDisposable
    {
        public static readonly Holder None = new(null, Guid.Empty);
        private int _released;

        public void Dispose()
        {
            if (owner is null || Interlocked.Exchange(ref _released, 1) == 1) return;
            owner._held.TryRemove(new KeyValuePair<Guid, Holder>(connectionId, this));
        }
    }
}
