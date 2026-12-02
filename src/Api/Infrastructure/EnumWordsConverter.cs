using System.Text.Json;
using System.Text.Json.Serialization;

namespace Budgeting.Api.Infrastructure;

/// <summary>
/// Reads an enum only from one of its own words (camelCase, case ignored) and writes it as that word. A number, a
/// numeric string ("7"), a list of names ("weekly, monthly") or any other word is refused with a <see cref="JsonException"/>,
/// which the framework answers with a 400. The framework's <see cref="JsonStringEnumConverter"/> accepts numeric strings
/// even with <c>allowIntegerValues: false</c>, so a value outside the enum could be stored and break a later read.
/// </summary>
public sealed class EnumWordsConverter : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(Words<>).MakeGenericType(typeToConvert))!;

    private sealed class Words<T> : JsonConverter<T> where T : struct, Enum
    {
        private static readonly Dictionary<string, T> ByWord =
            Enum.GetValues<T>().GroupBy(Word).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<T, string> ToWord = Enum.GetValues<T>().Distinct().ToDictionary(v => v, Word);

        private static string Word(T value) => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && reader.GetString() is { } text && ByWord.TryGetValue(text, out var value)
                ? value
                : throw new JsonException($"The value is not one of the words for {typeof(T).Name}.");

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            // A value outside the enum (a row stored before words were required) is written as its number, as before.
            if (ToWord.TryGetValue(value, out var word)) writer.WriteStringValue(word);
            else writer.WriteNumberValue(Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
        }

        public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetString() is { } text && ByWord.TryGetValue(text, out var value)
                ? value
                : throw new JsonException($"The name is not one of the words for {typeof(T).Name}.");

        public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WritePropertyName(ToWord.TryGetValue(value, out var word) ? word : value.ToString());
    }
}
