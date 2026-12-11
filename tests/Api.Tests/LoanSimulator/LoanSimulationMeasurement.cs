using System.Diagnostics;
using System.Text.Json.Nodes;
using Budgeting.Api.Tests.Import;
using Xunit.Abstractions;
using static Budgeting.Api.Tests.LoanSimulator.LoanSimKit;

namespace Budgeting.Api.Tests.LoanSimulator;

/// <summary>
/// How long the largest run takes through the endpoint: weekly over 600 months, every Advanced part on, 50 rate changes and 50
/// redraws. A measurement, skipped unless <c>LOAN_SIM_MEASURE=1</c>.
/// </summary>
public class LoanSimulationMeasurement(ITestOutputHelper output)
{
    [MeasurementFact("LOAN_SIM_MEASURE")]
    public async Task The_largest_run_through_the_endpoint()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        var start = new DateOnly(2026, 12, 10);
        var body = Example(advanced: true)
            .With("frequency", "weekly").With("termMonths", 600).With("balanceCents", 200_000_000).With("repaymentCents", 100_000)
            .With("property", new JsonObject { ["valueCents"] = 300_000_000, ["growthBp"] = 400 })
            .With("rateChanges", new JsonArray(Enumerable.Range(1, 50).Select(i => (JsonNode)new JsonObject
            {
                ["date"] = start.AddMonths(i * 11).ToString("yyyy-MM-dd"), ["rateBasisPoints"] = 450 + i % 7 * 50, ["fromLoan"] = false,
            }).ToArray()))
            .With("redraws", new JsonArray(Enumerable.Range(1, 50).Select(i => (JsonNode)new JsonObject
            {
                ["date"] = start.AddMonths(i * 11).AddDays(3).ToString("yyyy-MM-dd"), ["cents"] = 500_000,
            }).ToArray()));
        await api.Ok(Run(api, body));

        var times = new List<long>();
        for (var i = 0; i < 5; i++)
        {
            var clock = Stopwatch.StartNew();
            var answer = await api.Ok(Run(api, body));
            clock.Stop();
            times.Add(clock.ElapsedMilliseconds);
            Assert.NotEqual(System.Text.Json.JsonValueKind.Null, answer.GetProperty("recycling").ValueKind);
        }
        output.WriteLine($"Largest run through the endpoint: {string.Join(", ", times)} ms (best {times.Min()} ms).");
    }
}
