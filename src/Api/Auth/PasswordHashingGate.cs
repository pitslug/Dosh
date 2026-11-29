namespace Budgeting.Api.Auth;

/// <summary>
/// Caps how many Argon2 operations run at once. Each one holds about 19 MiB, so without a cap a burst of
/// requests could exhaust memory before anyone has authenticated. Every password hash and verify goes through
/// <see cref="TryRunAsync{T}"/>; a caller that cannot get a slot within <see cref="Wait"/> is told to back off (429).
/// </summary>
public sealed class PasswordHashingGate
{
    /// <summary>One slot per processor, at least 2 and at most 8 (8 x 19 MiB is about 150 MiB at worst).</summary>
    public static int DefaultSlots => Math.Clamp(Environment.ProcessorCount, 2, 8);
    public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim _slots;
    private long _admitted;

    public PasswordHashingGate() : this(DefaultSlots, DefaultWait) { }

    public PasswordHashingGate(int slots, TimeSpan wait)
    {
        _slots = new SemaphoreSlim(slots, Math.Max(slots, 1));
        Wait = wait;
    }

    public TimeSpan Wait { get; }

    /// <summary>How many pieces of work have been let through so far. For tests and diagnostics.</summary>
    public long Admitted => Interlocked.Read(ref _admitted);

    /// <summary>Runs <paramref name="work"/> in a slot. Returns false, without running it, if no slot came free in time.</summary>
    public async Task<(bool Ran, T Result)> TryRunAsync<T>(Func<Task<T>> work, CancellationToken ct = default)
    {
        if (!await _slots.WaitAsync(Wait, ct)) return (false, default!);
        try
        {
            Interlocked.Increment(ref _admitted);
            return (true, await work());
        }
        finally
        {
            _slots.Release();
        }
    }

    public Task<(bool Ran, T Result)> TryRunAsync<T>(Func<T> work, CancellationToken ct = default) =>
        TryRunAsync(() => Task.FromResult(work()), ct);
}
