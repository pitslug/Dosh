using Budgeting.Api.Logging;

namespace Budgeting.Api.SameAccount;

/// <summary>
/// The warning for refused connections (docs/SPEC.md 4.34): the first is written at once, and those of the next ten minutes
/// are only counted, into the line the first refusal after them writes. So another account that keeps trying cannot fill
/// the log. Timed on the monotonic clock.
/// </summary>
public sealed class RefusalNotes(ILogger logger, TimeProvider clock)
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

    private readonly object _lock = new();
    private long? _written;
    private long _refused;

    public void Refused()
    {
        long refused;
        lock (_lock)
        {
            _refused++;
            if (_written is { } last && clock.GetElapsedTime(last) < Every) return;
            _written = clock.GetTimestamp();
            refused = _refused;
            _refused = 0;
        }
        AppEvents.ConnectionRefused(logger, refused);
    }
}
