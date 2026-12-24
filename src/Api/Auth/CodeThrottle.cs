namespace Budgeting.Api.Auth;

/// <summary>What a code was sent for. Each is counted apart, so a copied cookie cannot use up the tries for signing in.</summary>
public enum CodePurpose { SignIn, FreshSignIn, Confirm }

/// <summary>
/// Limits wrong authenticator codes by person and purpose (docs/SPEC.md 4.45): <see cref="MaxWrong"/> in
/// <see cref="Window"/> and <see cref="MaxWrongADay"/> in <see cref="Day"/>. A code has six digits, so the limits by address of
/// <see cref="LoginThrottle"/> are not enough alone. A place is reserved <em>before</em> the code is judged; a wrong code
/// leaves it standing. Only someone who knows the password, or holds a session, reaches it, so its keys are few. In memory, as
/// the other throttles are, with expired entries swept at least once every <see cref="SweepEvery"/>. Backup codes never come here.
/// </summary>
public sealed class CodeThrottle(TimeProvider time)
{
    public const int MaxWrong = 5;
    public const int MaxWrongADay = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan Day = TimeSpan.FromHours(24);
    public static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(1);

    private readonly object _lock = new();
    private readonly Dictionary<(Guid UserId, CodePurpose Purpose), Counts> _counts = [];
    private DateTimeOffset _lastSweep = DateTimeOffset.MinValue;

    /// <summary>Reserves a place for one code, or null, reserving nothing, when either limit is reached.</summary>
    public Place? TryBegin(Guid userId, CodePurpose purpose)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (now - _lastSweep >= SweepEvery) Sweep(now);
            if (!_counts.TryGetValue((userId, purpose), out var counts)) _counts[(userId, purpose)] = counts = new Counts(now);
            if (now - counts.Recent.Start >= Window) counts.Recent = new Counter(now);
            if (now - counts.Day.Start >= Day) counts.Day = new Counter(now);
            if (counts.Recent.Wrong >= MaxWrong || counts.Day.Wrong >= MaxWrongADay) return null;
            counts.Recent.Wrong++;
            counts.Day.Wrong++;
            return new Place(this, counts, counts.Recent, counts.Day);
        }
    }

    private void Sweep(DateTimeOffset now)
    {
        _lastSweep = now;
        foreach (var key in _counts.Where(c => now - c.Value.Recent.Start >= Window && now - c.Value.Day.Start >= Day).Select(c => c.Key).ToList())
            _counts.Remove(key);
    }

    /// <summary>How many keys are held now, for tests of what is kept.</summary>
    internal int TrackedKeys
    {
        get { lock (_lock) return _counts.Count; }
    }

    /// <summary>
    /// One reserved place. Leave it for a wrong code. It holds the counters it was taken from, so a place given back after a
    /// window ended takes nothing off the next one.
    /// </summary>
    public sealed class Place
    {
        private readonly CodeThrottle _throttle;
        private readonly Counts _counts;
        private readonly Counter _recent;
        private readonly Counter _day;

        internal Place(CodeThrottle throttle, Counts counts, Counter recent, Counter day) =>
            (_throttle, _counts, _recent, _day) = (throttle, counts, recent, day);

        /// <summary>The code was right: the place is given back and the 15-minute count starts again. The day's other wrong codes stand.</summary>
        public void Right()
        {
            lock (_throttle._lock)
            {
                _day.Wrong--;
                _counts.Recent = new Counter(_counts.Recent.Start);
            }
        }

        /// <summary>The code was never judged (the database was busy, or the secret cannot be read): the place is given back.</summary>
        public void NotJudged()
        {
            lock (_throttle._lock)
            {
                _recent.Wrong--;
                _day.Wrong--;
            }
        }
    }

    internal sealed class Counts(DateTimeOffset now)
    {
        public Counter Recent { get; set; } = new(now);
        public Counter Day { get; set; } = new(now);
    }

    internal sealed class Counter(DateTimeOffset start)
    {
        public DateTimeOffset Start { get; } = start;
        public int Wrong { get; set; }
    }
}
