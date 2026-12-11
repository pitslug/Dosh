using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Tests.Budget;
using static Budgeting.Api.Tests.LoanSimulator.LoanSimKit;

namespace Budgeting.Api.Tests.LoanSimulator;

/// <summary>
/// The web fixtures answer every run with the server's own answer for the example inputs (docs/SPEC.md 4.27, "Building 4.27",
/// W): the owner's example figures (the mock-up's default Mortgage scenario, started 10 December 2026), Simple and Advanced,
/// through the real endpoint under a fixed clock. This test fails when the server's answer changes; with
/// <c>RECORD_FIXTURES=1</c> it writes the files and still fails, so a recording run never passes.
/// </summary>
public class LoanSimulationFixtureTests
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static TheoryData<bool, string> Files => new()
    {
        { false, "loanSimulation.example.json" },
        { true, "loanSimulation.advanced.json" },
    };

    [Theory]
    [MemberData(nameof(Files))]
    public async Task The_recorded_answer_for_the_example_inputs_is_the_servers_answer(bool advanced, string file)
    {
        using var app = new FixedDateApp("2026-12-10");
        var answer = await app.Api.Ok(Run(app.Api, Example(advanced)));
        var text = JsonNode.Parse(answer.GetRawText())!.ToJsonString(Indented).Replace("\r\n", "\n") + "\n";
        var path = Path.Combine(RepoRoot(), "src", "web", "src", "api", "fixtures", file);

        if (Environment.GetEnvironmentVariable("RECORD_FIXTURES") == "1")
        {
            await File.WriteAllTextAsync(path, text);
            Assert.Fail($"{file} recorded; run again without RECORD_FIXTURES.");
        }

        Assert.True(File.Exists(path), $"{file} is missing: run this test with RECORD_FIXTURES=1 to write it.");
        var recorded = (await File.ReadAllTextAsync(path)).Replace("\r\n", "\n");
        Assert.True(recorded == text, $"The server's answer for the example inputs has changed: re-record {file} with RECORD_FIXTURES=1 and check the web fixtures.");
    }
}
