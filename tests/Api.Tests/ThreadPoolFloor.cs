using System.Runtime.CompilerServices;

namespace Budgeting.Api.Tests;

/// <summary>
/// The suite keeps dozens of test hosts busy at once, and on sqlite every query, and every host's start, holds a thread-pool
/// thread until it finishes. On a four-core CI runner the pool's own growth (a thread or two a second) fell behind at the start
/// of the run on 12 December 2026, and requests queued past the client's 100-second timeout in tens of tests at once, while
/// the same suite passed on a machine with more cores. Starting the pool with enough threads removes the wait; it changes no
/// test's outcome, only when its work is scheduled.
/// </summary>
internal static class ThreadPoolFloor
{
    [ModuleInitializer]
    internal static void Raise()
    {
        ThreadPool.GetMinThreads(out var workers, out var io);
        ThreadPool.SetMinThreads(Math.Max(workers, 128), Math.Max(io, 128));
    }
}
