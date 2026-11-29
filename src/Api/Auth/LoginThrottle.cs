namespace Budgeting.Api.Auth;

/// <summary>
/// Limits password sign-in attempts in a fixed window, on two keys:
/// <list type="bullet">
/// <item>(username, client address): repeated guesses at one account from one place. Keyed on the pair, so a
/// stranger elsewhere cannot lock a user out of their own account.</item>
/// <item>client address: one place guessing across many usernames.</item>
/// </list>
/// An attempt is reserved against both limits <em>before</em> any database or hashing work, so parallel requests
/// cannot all slip past a check and only count afterwards. A successful sign-in clears the (username, address)
/// count but still counts against the address. Unknown usernames count exactly like known ones.
/// State is in memory: a restart clears it, which is acceptable for a single-instance app.
/// </summary>
public sealed class LoginThrottle(TimeProvider time)
{
    public const int MaxFailuresPerUsernameAndAddress = 5;
    public const int MaxFailuresPerAddress = 20;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    /// <summary>Above this many tracked keys, expired entries are swept so a spray of made-up usernames cannot grow memory without bound.</summary>
    private const int SweepThreshold = 10_000;

    private readonly object _lock = new();
    private readonly Dictionary<string, Counter> _counters = new(StringComparer.Ordinal);

    /// <summary>
    /// Reserves one attempt for this username and address. Returns false, reserving nothing, if either limit
    /// is already reached. <paramref name="normalisedUsername"/> must come from <see cref="UsernameRules.Normalise"/>.
    /// </summary>
    public bool TryBeginAttempt(string normalisedUsername, string address)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (_counters.Count > SweepThreshold) Sweep(now);
            var pairKey = PairKey(normalisedUsername, address);
            var addressKey = AddressKey(address);
            if (Count(pairKey, now) >= MaxFailuresPerUsernameAndAddress || Count(addressKey, now) >= MaxFailuresPerAddress) return false;
            Increment(pairKey, now);
            Increment(addressKey, now);
            return true;
        }
    }

    /// <summary>
    /// The attempt succeeded: clear the pair's count. The address count keeps this attempt, so an account holder
    /// cannot alternate their own sign-ins with guesses at other usernames to stay under the address limit.
    /// </summary>
    public void RecordSuccess(string normalisedUsername, string address)
    {
        lock (_lock) _counters.Remove(PairKey(normalisedUsername, address));
    }

    /// <summary>The attempt was never judged (for example the server was too busy to check it): give back both places.</summary>
    public void CancelAttempt(string normalisedUsername, string address)
    {
        lock (_lock)
        {
            Decrement(PairKey(normalisedUsername, address));
            Decrement(AddressKey(address));
        }
    }

    // The address comes first and can never contain "\n", so the first "\n" always marks where the username starts.
    private static string PairKey(string normalisedUsername, string address) => "p:" + address + "\n" + normalisedUsername;
    private static string AddressKey(string address) => "a:" + address;

    private int Count(string key, DateTimeOffset now) =>
        _counters.TryGetValue(key, out var c) && now - c.WindowStart < Window ? c.Attempts : 0;

    private void Increment(string key, DateTimeOffset now)
    {
        if (_counters.TryGetValue(key, out var c) && now - c.WindowStart < Window) c.Attempts++;
        else _counters[key] = new Counter { WindowStart = now, Attempts = 1 };
    }

    private void Decrement(string key)
    {
        if (!_counters.TryGetValue(key, out var c)) return;
        if (--c.Attempts <= 0) _counters.Remove(key);
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach (var key in _counters.Where(kv => now - kv.Value.WindowStart >= Window).Select(kv => kv.Key).ToList())
            _counters.Remove(key);
    }

    private sealed class Counter
    {
        public DateTimeOffset WindowStart { get; init; }
        public int Attempts { get; set; }
    }
}
