using System.Text.Json;
using Budgeting.Api.Logging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Budgeting.Api.Tests.Logging;

/// <summary>The shape of a log line (docs/SPEC.md 6.1): one line per entry, and never an exception's message.</summary>
public class LogFormatterTests
{
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.CreateCustomTimeZone("Test+10", TimeSpan.FromHours(10), "Test+10", "Test+10");

    // 2026-11-30 21:42:11.305 UTC is 07:42:11.305 on 1 December at +10:00.
    private static readonly FixedLocalClock Clock = new(new DateTimeOffset(2026, 11, 30, 21, 42, 11, 305, TimeSpan.Zero), Brisbane);

    private sealed class State(string template, params (string Key, object? Value)[] values) : List<KeyValuePair<string, object?>>(
        values.Select(v => new KeyValuePair<string, object?>(v.Key, v.Value)).Append(new("{OriginalFormat}", template)))
    {
        public override string ToString() => template;
    }

    private static string Text(LogLevel level, string category, State state, Exception? exception = null)
    {
        var writer = new StringWriter();
        new TextLogFormatter(Clock).Write(new LogEntry<State>(level, category, default, state, exception, (s, _) => s.ToString()), null, writer);
        return writer.ToString();
    }

    private static string Json(LogLevel level, string category, State state, Exception? exception = null)
    {
        var writer = new StringWriter();
        new JsonLogFormatter(Clock).Write(new LogEntry<State>(level, category, default, state, exception, (s, _) => s.ToString()), null, writer);
        return writer.ToString();
    }

    private static Exception Thrown()
    {
        try
        {
            try
            {
                throw new ArgumentException("inner secret: Quokka Pantry");
            }
            catch (Exception inner)
            {
                throw new InvalidOperationException("outer secret: $987.65 to Bilby Bakery", inner);
            }
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    [Fact]
    public void A_line_is_month_day_local_time_level_message_then_key_value_pairs_with_the_area_last()
    {
        var line = Text(LogLevel.Warning, "Budgeting.Api.Requests",
            new State("Request refused {Method} {Path} {Status} {Code} {Ms}", ("Method", "POST"), ("Path", "/api/x"), ("Status", 409), ("Code", "import-stopped"), ("Ms", 842L)));

        Assert.Equal("Dec 01 07:42:11.305 WRN Request refused method=POST path=/api/x status=409 code=import-stopped ms=842 area=Requests" + Environment.NewLine, line);
    }

    [Fact]
    public void A_value_with_a_space_or_quote_is_quoted_and_a_null_value_is_left_out()
    {
        var line = Text(LogLevel.Information, "Budgeting.Api.Auth.Thing",
            new State("Something happened {Where} {Who} {Said}", ("Where", "two words"), ("Who", null), ("Said", "a \"quote\"")));

        Assert.Equal("Dec 01 07:42:11.305 INF Something happened where=\"two words\" said=\"a \\\"quote\\\"\" area=Thing" + Environment.NewLine, line);
    }

    [Fact]
    public void Placeholders_inside_a_sentence_are_lifted_out_and_the_sentence_is_tidied()
    {
        var line = Text(LogLevel.Information, "Budgeting.Api.Budgets.BudgetRemoval",
            new State("Budget {BudgetId} was deleted ({FailureType}): {Reason}.", ("BudgetId", "b1"), ("FailureType", "X"), ("Reason", "r")));

        Assert.StartsWith("Dec 01 07:42:11.305 INF Budget was deleted. budgetId=b1 failureType=X reason=r area=BudgetRemoval", line);
    }

    [Theory]
    [InlineData(LogLevel.Trace, "TRC")]
    [InlineData(LogLevel.Debug, "DBG")]
    [InlineData(LogLevel.Information, "INF")]
    [InlineData(LogLevel.Warning, "WRN")]
    [InlineData(LogLevel.Error, "ERR")]
    [InlineData(LogLevel.Critical, "CRT")]
    public void Each_level_is_a_three_letter_word(LogLevel level, string word) =>
        Assert.Equal(word, Text(level, "Budgeting.Api.X", new State("Hello")).Split(' ')[3]);

    [Fact]
    public void An_exception_adds_its_type_and_stack_on_indented_lines_and_never_its_message()
    {
        var ex = Thrown();
        var text = Text(LogLevel.Error, "Budgeting.Api.Requests", new State("Request failed {Status}", ("Status", 500)), ex);
        var lines = text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("Dec 01 07:42:11.305 ERR Request failed status=500 area=Requests", lines[0]);
        Assert.Equal("    System.InvalidOperationException", lines[1]);
        Assert.Contains(lines, l => l.StartsWith("       at ", StringComparison.Ordinal) && l.Contains(nameof(Thrown)));
        Assert.Contains("    ---> System.ArgumentException", lines);
        Assert.All(lines.Skip(1), l => Assert.StartsWith("    ", l));
        Assert.DoesNotContain("secret", text);
        Assert.DoesNotContain("Quokka", text);
        Assert.DoesNotContain("987.65", text);
    }

    [Fact]
    public void A_framework_line_keeps_its_own_wording_and_an_exception_among_its_values_shows_only_its_type()
    {
        var ex = Thrown();
        var text = Text(LogLevel.Error, "Microsoft.EntityFrameworkCore.Update",
            new State("An exception occurred for '{contextType}'.{newline}{exception}", ("contextType", "AppDbContext"), ("newline", Environment.NewLine), ("exception", ex)), ex);

        var first = text.Split(Environment.NewLine)[0];
        Assert.Equal("Dec 01 07:42:11.305 ERR An exception occurred for 'AppDbContext'. System.InvalidOperationException area=Update", first);
        Assert.DoesNotContain("secret", text);
    }

    [Fact]
    public void Control_characters_and_unicode_line_separators_are_escaped_in_values_and_framework_messages()
    {
        const string nasty = "a\u001B[31mb\u2028c\u2029d\u0085e\nf\u0000g";
        var app = Text(LogLevel.Information, "Budgeting.Api.Requests", new State("Request refused {Path}", ("Path", nasty)));
        var framework = Text(LogLevel.Warning, "Microsoft.AspNetCore.Something", new State("Saw {thing} here", ("thing", nasty)));
        var json = Json(LogLevel.Information, "Budgeting.Api.Requests", new State("Request refused {Path}", ("Path", nasty)));

        Assert.Contains(@"path=""a\u001B[31mb\u2028c\u2029d\u0085e\u000Af\u0000g""", app, StringComparison.Ordinal);
        Assert.Contains(@"Saw a\u001B[31mb\u2028c\u2029d\u0085e", framework, StringComparison.Ordinal);
        foreach (var text in new[] { app, framework, json })
        {
            var body = text.TrimEnd('\r', '\n');
            Assert.DoesNotContain(body, c => char.IsControl(c) || c is '\u2028' or '\u2029' or '\u0085');
        }
        Assert.Equal(nasty, JsonDocument.Parse(json).RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void A_message_never_spans_lines()
    {
        var text = Text(LogLevel.Information, "Microsoft.EntityFrameworkCore.Database.Command",
            new State("Executed{newline}SELECT 1", ("newline", "\n")));
        Assert.Equal("Dec 01 07:42:11.305 INF Executed SELECT 1 area=Command" + Environment.NewLine, text);
    }

    [Fact]
    public void The_json_line_is_one_object_with_time_level_area_message_values_and_an_exception_type_without_its_message()
    {
        var ex = Thrown();
        var text = Json(LogLevel.Error, "Budgeting.Api.Requests",
            new State("Request failed {Status} {Path}", ("Status", 500), ("Path", "/api/x")), ex);

        Assert.Single(text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        var json = JsonDocument.Parse(text).RootElement;
        Assert.Equal("2026-12-01T07:42:11.305+10:00", json.GetProperty("time").GetString());
        Assert.Equal("ERR", json.GetProperty("level").GetString());
        Assert.Equal("Requests", json.GetProperty("area").GetString());
        Assert.Equal("Request failed", json.GetProperty("message").GetString());
        Assert.Equal(500, json.GetProperty("status").GetInt32());
        Assert.Equal("/api/x", json.GetProperty("path").GetString());
        Assert.Equal("System.InvalidOperationException", json.GetProperty("exception").GetProperty("type").GetString());
        Assert.Contains(nameof(Thrown), json.GetProperty("exception").GetProperty("stackTrace").GetString());
        Assert.DoesNotContain("secret", text);
    }
}
