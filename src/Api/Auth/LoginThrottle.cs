namespace Budgeting.Api.Auth;

/// <summary>
/// Limits failed password sign-ins per username and per client address, in a fixed window.
/// Unknown usernames are counted exactly like known ones, so the limit reveals nothing about which exist.
/// Only failures count, so a household behind one address can keep signing in normally.
/// State is in memory: a restart clears it, which is acceptable for a single-instance app.
/// </summary>
public sealed class LoginThrottle(TimeProvider time)
{
    public const int MaxFailuresPerUsername = 5;
    public const int MaxFailuresPerAddress = 20;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    /// <summary>Above this many tracked keys, expired entries are swept so a spray of made-up usernames cannot grow memory without bound.</summary>
    private const int SweepThreshold = 10_000;

    private readonly object _lock = new();
    private readonly Dictionary<string, Counter> _counters = new(StringComparer.Ordinal);

    public bool IsBlocked(string normalisedUsername, string address)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            return Count(UserKey(normalisedUsername), now) >= MaxFailuresPerUsername
                || Count(AddressKey(address), now) >= MaxFailuresPerAddress;
        }
    }

    public void RecordFailure(string normalisedUsername, string address)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (_counters.Count > SweepThreshold) Sweep(now);
            Increment(UserKey(normalisedUsername), now);
            Increment(AddressKey(address), now);
        }
    }

    /// <summary>A successful sign-in clears the username's failures. The address count is left to expire.</summary>
    public void RecordSuccess(string normalisedUsername)
    {
        lock (_lock) _counters.Remove(UserKey(normalisedUsername));
    }

    private static string UserKey(string normalisedUsername) => "u:" + normalisedUsername;
    private static string AddressKey(string address) => "a:" + address;

    private int Count(string key, DateTimeOffset now) =>
        _counters.TryGetValue(key, out var c) && now - c.WindowStart < Window ? c.Failures : 0;

    private void Increment(string key, DateTimeOffset now)
    {
        if (_counters.TryGetValue(key, out var c) && now - c.WindowStart < Window) c.Failures++;
        else _counters[key] = new Counter { WindowStart = now, Failures = 1 };
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach (var key in _counters.Where(kv => now - kv.Value.WindowStart >= Window).Select(kv => kv.Key).ToList())
            _counters.Remove(key);
    }

    private sealed class Counter
    {
        public DateTimeOffset WindowStart { get; init; }
        public int Failures { get; set; }
    }
}
