using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Budgeting.Api.Tests.Phone;

/// <summary>
/// <c>src/phone/contract.json</c> (docs/SPEC.md 4.41): what an installed phone app sends and reads, which the server goes on
/// accepting and answering. The app's own tests write it down (<c>src/phone/src/contractWatch.ts</c>).
/// </summary>
public sealed class PhoneContract
{
    /// <param name="Optional">What the app sends, and the refusals it knows, only once a server has asked for it (docs/SPEC.md 4.45).</param>
    public sealed record Call(string Name, string Method, string Path, IReadOnlyList<string> Queries, IReadOnlyList<string> Bodies, IReadOnlyDictionary<string, string[]> Answer, Optional Optional);

    public sealed record Optional(IReadOnlyList<string> Bodies, IReadOnlyList<string> Refusals)
    {
        public bool IsNone => Bodies.Count == 0 && Refusals.Count == 0;
    }

    private readonly HashSet<string> _found = [];

    private PhoneContract(JsonNode file)
    {
        Words = file["words"]!.AsObject().ToDictionary(w => w.Key, w => w.Value!.AsArray().Select(x => x!.GetValue<string>()).ToArray());
        Calls = file["calls"]!.AsObject().Select(c =>
        {
            var parts = c.Key.Split(' ');
            return new Call(c.Key, parts[0], "/api" + parts[1],
                c.Value!["queries"]?.AsArray().Select(q => "?" + q!.GetValue<string>()).ToArray() ?? [""],
                c.Value["bodies"]?.AsArray().Select(b => b!.ToJsonString()).ToArray() ?? [""],
                c.Value["answer"]?.AsObject().ToDictionary(a => a.Key, a => a.Value!.GetValue<string>().Split(" or ")) ?? [],
                new Optional(c.Value["optional"]?["bodies"]?.AsArray().Select(b => b!.ToJsonString()).ToArray() ?? [],
                    c.Value["optional"]?["refusals"]?.AsArray().Select(r => r!.GetValue<string>()).ToArray() ?? []));
        }).ToList();
    }

    public IReadOnlyDictionary<string, string[]> Words { get; }
    public IReadOnlyList<Call> Calls { get; }

    public static PhoneContract Read([CallerFilePath] string here = "") =>
        new(JsonNode.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "src", "phone", "contract.json")))!);

    /// <summary>What is wrong with one answer: a listed field of a type the app does not read.</summary>
    public IEnumerable<string> Wrong(Call call, JsonElement answer)
    {
        foreach (var (path, types) in call.Answer)
        {
            foreach (var value in At(answer, path.Split('.')))
            {
                _found.Add(call.Name + " " + path);
                var type = TypeOf(value);
                if (!types.Contains(type)) yield return $"{call.Name}: {path} is {type}, and the app reads {string.Join(" or ", types)}";
            }
        }
    }

    /// <summary>The listed fields no answer held at all.</summary>
    public IEnumerable<string> NeverSent(IEnumerable<Call> calls) =>
        calls.SelectMany(c => c.Answer.Keys.Select(p => c.Name + " " + p)).Where(p => !_found.Contains(p)).Select(p => p + " is in no answer");

    /// <summary>The listed fields that allow for less than the server's own type can send.</summary>
    public static IEnumerable<string> Narrower(Call call, Type answer)
    {
        foreach (var (path, types) in call.Answer)
        {
            var (type, mayBeNull) = (answer, false);
            string? missing = null;
            foreach (var part in path.Split('.'))
            {
                var each = part.EndsWith("[]", StringComparison.Ordinal);
                var field = each ? part[..^2] : part;
                if (field.Length > 0)
                {
                    var property = type.GetProperties().SingleOrDefault(p => (p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(p.Name)) == field);
                    if (property is null) { missing = $"{call.Name}: {path} is not in {type.Name}"; break; }
                    // Left out of the answer when null, so never sent as null.
                    var leftOut = property.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition == JsonIgnoreCondition.WhenWritingNull;
                    mayBeNull = !leftOut && new NullabilityInfoContext().Create(property).ReadState == NullabilityState.Nullable;
                    type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                }
                if (!each) continue;
                type = type.GetInterfaces().Prepend(type).Single(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IEnumerable<>)).GetGenericArguments()[0];
                mayBeNull = false;
            }
            if (missing is not null) { yield return missing; continue; }
            var sent = JsonTypeOf(type);
            if (!types.Contains(sent)) yield return $"{call.Name}: {path} is {sent}, and the list says {string.Join(" or ", types)}";
            if (mayBeNull && !types.Contains("null")) yield return $"{call.Name}: {path} may be null, and the list says {string.Join(" or ", types)}";
        }
    }

    private static string JsonTypeOf(Type type) =>
        type == typeof(bool) ? "boolean"
        : type == typeof(int) || type == typeof(long) ? "number"
        : type == typeof(string) || type.IsEnum || type == typeof(Guid) || type == typeof(DateOnly) || type == typeof(DateTimeOffset) ? "string"
        : typeof(System.Collections.IEnumerable).IsAssignableFrom(type) ? "array" : "object";

    private static IEnumerable<JsonElement> At(JsonElement from, ReadOnlyMemory<string> path)
    {
        if (path.Length == 0) return [from];
        var name = path.Span[0];
        var each = name.EndsWith("[]", StringComparison.Ordinal);
        var field = each ? name[..^2] : name;
        if (field.Length > 0)
        {
            if (from.ValueKind != JsonValueKind.Object || !from.TryGetProperty(field, out var value)) return [];
            from = value;
        }
        if (!each) return At(from, path[1..]);
        return from.ValueKind == JsonValueKind.Array ? from.EnumerateArray().SelectMany(x => At(x, path[1..])) : [];
    }

    private static string TypeOf(JsonElement x) => x.ValueKind switch
    {
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Null => "null",
        _ => x.ValueKind.ToString().ToLowerInvariant(),
    };
}
