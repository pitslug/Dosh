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
/// State is in memory: a restart clears it, which is acceptable for a single-instance app. A username longer than any
/// account can have (<see cref="UsernameRules.MaxLength"/>) counts against the address alone and is never kept as a key,
/// so an anonymous body cannot grow memory; expired entries are swept at least once every <see cref="SweepEvery"/>, not
/// only above a count of keys.
/// </summary>
public sealed class LoginThrottle(TimeProvider time)
{
    public const int MaxFailuresPerUsernameAndAddress = 5;
    public const int MaxFailuresPerAddress = 20;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    /// <summary>Above this many tracked keys, expired entries are swept at once.</summary>
    private const int SweepThreshold = 10_000;

    /// <summary>The longest time between sweeps of expired entries.</summary>
    public static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(1);

    private DateTimeOffset _lastSweep = DateTimeOffset.MinValue;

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
            if (_counters.Count > SweepThreshold || now - _lastSweep >= SweepEvery) Sweep(now);
            var pairKey = PairKey(normalisedUsername, address);
            var addressKey = AddressKey(address);
            if ((pairKey is not null && Count(pairKey, now) >= MaxFailuresPerUsernameAndAddress) || Count(addressKey, now) >= MaxFailuresPerAddress) return false;
            if (pairKey is not null) Increment(pairKey, now);
            Increment(addressKey, now);
            return true;
        }
    }

    /// <summary>
    /// Reserves one attempt against the address alone, for a proof that names no password (a two-step sign-in code at a fresh
    /// sign-in): it is bounded as every other attempt from there is, and uses up none of the person's tries for signing in.
    /// </summary>
    public bool TryBeginAddressAttempt(string address)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (_counters.Count > SweepThreshold || now - _lastSweep >= SweepEvery) Sweep(now);
            if (Count(AddressKey(address), now) >= MaxFailuresPerAddress) return false;
            Increment(AddressKey(address), now);
            return true;
        }
    }

    /// <summary>
    /// The attempt succeeded: clear the pair's count. The address count keeps this attempt, so an account holder
    /// cannot alternate their own sign-ins with guesses at other usernames to stay under the address limit.
    /// </summary>
    public void RecordSuccess(string normalisedUsername, string address)
    {
        lock (_lock)
        {
            if (PairKey(normalisedUsername, address) is { } pairKey) _counters.Remove(pairKey);
        }
    }

    /// <summary>The attempt was never judged (for example the server was too busy to check it): give back both places.</summary>
    public void CancelAttempt(string normalisedUsername, string address)
    {
        lock (_lock)
        {
            if (PairKey(normalisedUsername, address) is { } pairKey) Decrement(pairKey);
            Decrement(AddressKey(address));
        }
    }

    // The address comes first and can never contain "\n", so the first "\n" always marks where the username starts. A name
    // no account can have gets no pair key at all: it is never stored.
    private static string? PairKey(string normalisedUsername, string address) =>
        normalisedUsername.Length > UsernameRules.MaxLength ? null : "p:" + address + "\n" + normalisedUsername;
    private static string AddressKey(string address) => "a:" + address;

    /// <summary>The key's attempts in the current window; an expired entry is removed as it is read.</summary>
    private int Count(string key, DateTimeOffset now)
    {
        if (!_counters.TryGetValue(key, out var c)) return 0;
        if (now - c.WindowStart < Window) return c.Attempts;
        _counters.Remove(key);
        return 0;
    }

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
        _lastSweep = now;
        foreach (var key in _counters.Where(kv => now - kv.Value.WindowStart >= Window).Select(kv => kv.Key).ToList())
            _counters.Remove(key);
    }

    /// <summary>How many keys are held now, for tests of what is kept.</summary>
    internal int TrackedKeys
    {
        get { lock (_lock) return _counters.Count; }
    }

    private sealed class Counter
    {
        public DateTimeOffset WindowStart { get; init; }
        public int Attempts { get; set; }
    }
}
