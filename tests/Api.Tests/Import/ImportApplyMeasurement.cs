using System.Diagnostics;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// Measures a first import's apply on the invented household (<see cref="ImportScaleKit"/>): wall time, database commands and
/// full change detections. Skipped unless IMPORT_APPLY_MEASURE=1; asserts no timing. IMPORT_APPLY_SIZES (default
/// "2000,9000") sets the sizes, IMPORT_APPLY_OUT a file to append the results to.
/// </summary>
public sealed class ImportApplyMeasurement(ITestOutputHelper output)
{
    [MeasurementFact("IMPORT_APPLY_MEASURE")]
    public async Task Measure_a_first_import_apply_at_several_sizes()
    {
        var sizes = (Environment.GetEnvironmentVariable("IMPORT_APPLY_SIZES") ?? "2000,9000")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(int.Parse);
        foreach (var size in sizes)
        {
            var counter = new ApplyCostCounter();
            using var app = new ImportApp(extra: [counter], quietLogs: true);
            app.Api.Client.Timeout = Timeout.InfiniteTimeSpan;
            app.X = ImportScaleKit.Household(size);
            var preview = await app.PreviewOk();
            counter.Reset();
            counter.Armed = true;
            var clock = Stopwatch.StartNew();
            var applied = await app.Api.Ok(app.Apply(preview.Str("planHash")!));
            var wall = clock.Elapsed;
            counter.Armed = false;
            var stored = 0;
            await app.WithDbAsync(async db => stored = await db.Set<Transaction>().CountAsync());
            var line = $"size {size}: planned creates {applied.Count("transactions", "created")}, transaction rows stored {stored}, " +
                $"apply wall {wall.TotalSeconds:F1}s, commands {counter.Commands} (other than inserts {counter.Queries}), full change detections {counter.Detects}, walks over the tracked rows (detection and saves included) {counter.Scans}";
            output.WriteLine(line);
            if (Environment.GetEnvironmentVariable("IMPORT_APPLY_OUT") is { Length: > 0 } path) await File.AppendAllTextAsync(path, line + "\n");
        }
    }
}

/// <summary>A measurement: skipped, and reported as skipped, unless its environment variable is "1".</summary>
public sealed class MeasurementFactAttribute : FactAttribute
{
    public MeasurementFactAttribute(string variable)
    {
        if (Environment.GetEnvironmentVariable(variable) != "1") Skip = $"A measurement; set {variable}=1 to run it.";
    }
}
