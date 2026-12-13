using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Budgeting.Api.Tests.LoanSimulator;

/// <summary>Bodies and helpers shared by the loan simulator tests (docs/SPEC.md 4.27). All figures are invented.</summary>
internal static class LoanSimKit
{
    public const string InvalidCode = "simulation_invalid";

    /// <summary>
    /// The owner's example figures as the mock-up's default Mortgage scenario holds them (<c>mockups/loan-simulator.html</c>,
    /// <c>EXAMPLE</c>), dated from 10 December 2026: Simple unless <paramref name="advanced"/>, the Advanced parts kept either way.
    /// </summary>
    public static JsonObject Example(bool advanced = false) => new()
    {
        ["balanceCents"] = 65_000_000,
        ["rateBasisPoints"] = 610,
        ["frequency"] = "fortnightly",
        ["startDate"] = "2026-12-10",
        ["firstRepayment"] = null,
        ["termMonths"] = 27 * 12,
        ["minimumCents"] = null,
        ["offsetCents"] = 4_000_000,
        ["offsetMonthlyCents"] = 150_000,
        ["repaymentCents"] = 210_000,
        ["lumpSums"] = new JsonArray(new JsonObject { ["date"] = "2027-07-15", ["cents"] = 1_500_000 }),
        ["rateChanges"] = new JsonArray(new JsonObject { ["date"] = "2027-12-10", ["rateBasisPoints"] = 585, ["fromLoan"] = false }),
        ["advanced"] = advanced,
        ["repaymentGrowthBp"] = 500,
        ["offsetGrowthBp"] = 0,
        ["bonus"] = new JsonObject { ["cents"] = 1_000_000, ["firstDate"] = "2027-09-15", ["growthBp"] = 500, ["to"] = "loan" },
        ["redraws"] = new JsonArray(new JsonObject { ["date"] = "2028-12-10", ["cents"] = 12_000_000 }),
        ["property"] = new JsonObject { ["valueCents"] = 110_000_000, ["growthBp"] = 400, ["accountId"] = null },
        ["headroom"] = new JsonObject { ["cents"] = 20_000_000, ["maxLvrBp"] = 8000, ["byDate"] = null },
        ["recycling"] = new JsonObject
        {
            ["on"] = true, ["shareBp"] = 10_000, ["fixedYearCents"] = 0, ["maxLvrBp"] = 8000, ["rateBasisPoints"] = null,
            ["yieldBp"] = 400, ["growthBp"] = 400, ["taxBp"] = 4700,
        },
    };

    /// <summary>A small loan typed in: $300,000.00 at 5.00% monthly over 25 years.</summary>
    public static JsonObject Small() => new()
    {
        ["balanceCents"] = 30_000_000,
        ["rateBasisPoints"] = 500,
        ["frequency"] = "monthly",
        ["startDate"] = "2026-12-10",
        ["termMonths"] = 300,
    };

    public static JsonObject With(this JsonObject body, string field, JsonNode? value)
    {
        var copy = (JsonObject)body.DeepClone();
        copy[field] = value;
        return copy;
    }

    public static JsonObject Without(this JsonObject body, string field)
    {
        var copy = (JsonObject)body.DeepClone();
        copy.Remove(field);
        return copy;
    }

    public static Task<HttpResponseMessage> Run(TestApi api, JsonNode body) => api.Send(HttpMethod.Post, "/api/loan-simulator/run", body.ToJsonString());

    public static Task<HttpResponseMessage> Send(TestApi api, HttpMethod method, string url, JsonNode body) => api.Send(method, url, body.ToJsonString());

    /// <summary>Asserts a 400 <c>simulation_invalid</c> and returns its words.</summary>
    public static async Task<string> Invalid(HttpResponseMessage response) => await Refusal(response, HttpStatusCode.BadRequest, InvalidCode);

    /// <summary>Asserts the status and code of a problem body and returns its detail.</summary>
    public static async Task<string> Refusal(HttpResponseMessage response, HttpStatusCode status, string? code)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {(int)status}, got {(int)response.StatusCode}: {text}");
        var root = JsonDocument.Parse(text).RootElement;
        if (code is null) Assert.False(root.TryGetProperty("code", out _), text);
        else Assert.Equal(code, root.GetProperty("code").GetString());
        return root.GetProperty("detail").GetString()!;
    }

    /// <summary>The repository's root (where <c>Budgeting.sln</c> is).</summary>
    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Budgeting.sln not found above the test binaries.");
    }
}
