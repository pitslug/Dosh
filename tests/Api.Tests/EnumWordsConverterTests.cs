using System.Text.Json;
using Budgeting.Api.Infrastructure;
using Budgeting.Engine.Needs;

namespace Budgeting.Api.Tests;

public class EnumWordsConverterTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { Converters = { new EnumWordsConverter() } };

    /// <summary>Every enum a request or answer could carry: the API's, the engine's, and the framework's DayOfWeek.</summary>
    public static TheoryData<Type> AllEnums()
    {
        var data = new TheoryData<Type>();
        foreach (var type in typeof(Program).Assembly.GetTypes().Concat(typeof(NeedMode).Assembly.GetTypes()).Append(typeof(DayOfWeek))
                     .Where(t => t.IsEnum).OrderBy(t => t.FullName, StringComparer.Ordinal))
            data.Add(type);
        return data;
    }

    [Theory]
    [MemberData(nameof(AllEnums))]
    public void The_converter_can_be_built_for_every_enum_and_reads_back_each_word_it_writes(Type type)
    {
        // Two members whose words collide (ignoring case) would throw in the converter's static set-up, on every request.
        foreach (var value in Enum.GetValues(type))
        {
            var json = JsonSerializer.Serialize(value, type, Options);
            Assert.StartsWith("\"", json, StringComparison.Ordinal);
            Assert.Equal(value, JsonSerializer.Deserialize(json, type, Options));
        }
    }

    [Theory]
    [InlineData("\"Numbat77123\"")]
    [InlineData("77123")]
    [InlineData("\"77123\"")]
    [InlineData("\"topUp, setAside\"")]
    public void A_refusal_message_never_quotes_what_was_sent(string json)
    {
        var refusal = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<NeedMode>(json, Options));
        Assert.DoesNotContain("Numbat", refusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("77123", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("setAside", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Words_are_read_ignoring_case_and_written_in_camel_case()
    {
        Assert.Equal(NeedMode.SetAside, JsonSerializer.Deserialize<NeedMode>("\"SETASIDE\"", Options));
        Assert.Equal("\"setAside\"", JsonSerializer.Serialize(NeedMode.SetAside, Options));
    }
}
