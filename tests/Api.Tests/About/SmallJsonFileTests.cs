using System.Text;
using System.Text.Json;
using Budgeting.Api.About;

namespace Budgeting.Api.Tests.About;

/// <summary>
/// The tray's small JSON files (docs/SPEC.md 4.35, 4.36) are read at most 1 KiB at a time: <see cref="SmallJsonFile.ReadBounded"/>
/// gives the bytes or null when longer and throws as the file system does; <see cref="SmallJsonFile.Read{T}"/> reads a JSON object
/// past a byte order mark and reads anything else as nothing, never throwing.
/// </summary>
public sealed class SmallJsonFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "small-json-" + Guid.NewGuid().ToString("N"));
    private const string FileName = "file.json";
    private string PathOf => Path.Combine(_dir, FileName);

    public SmallJsonFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private void Write(byte[] bytes) => File.WriteAllBytes(PathOf, bytes);

    private void Write(string text) => Write(Encoding.UTF8.GetBytes(text));

    private static string? Name(JsonElement root) => root.TryGetProperty("name", out var name) ? name.GetString() : null;

    [Fact]
    public void A_file_of_exactly_the_limit_is_read_and_one_byte_more_is_not()
    {
        var text = "{\"name\":\"a\"}";
        Write(text.Insert(1, new string(' ', SmallJsonFile.MaxBytes - text.Length)));
        Assert.Equal(SmallJsonFile.MaxBytes, SmallJsonFile.ReadBounded(_dir, FileName)!.Value.Length);
        Assert.Equal("a", SmallJsonFile.Read(_dir, FileName, Name));

        Write(text.Insert(1, new string(' ', SmallJsonFile.MaxBytes + 1 - text.Length)));
        Assert.Null(SmallJsonFile.ReadBounded(_dir, FileName));
        Assert.Null(SmallJsonFile.Read(_dir, FileName, Name));
    }

    [Fact]
    public void The_bounded_read_keeps_a_byte_order_mark_and_throws_for_a_missing_file()
    {
        Write([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("{}")]);
        Assert.Equal(5, SmallJsonFile.ReadBounded(_dir, FileName)!.Value.Length);
        Assert.Throws<FileNotFoundException>(() => SmallJsonFile.ReadBounded(_dir, "none.json"));
    }

    [Fact]
    public void The_json_read_skips_a_byte_order_mark()
    {
        Write([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("{\"name\":\"b\"}")]);
        Assert.Equal("b", SmallJsonFile.Read(_dir, FileName, Name));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[\"name\"]")]
    [InlineData("\"name\"")]
    [InlineData("{\"name\":\"\\ud800\"}")] // a lone surrogate: GetString throws InvalidOperationException
    [InlineData("{\"name\":3}")]           // GetString on a number throws InvalidOperationException
    public void Anything_but_a_readable_object_reads_as_nothing(string text)
    {
        Write(text);
        Assert.Null(SmallJsonFile.Read(_dir, FileName, Name));
    }

    [Fact]
    public void A_missing_file_or_folder_reads_as_nothing()
    {
        Assert.Null(SmallJsonFile.Read(_dir, "none.json", Name));
        Assert.Null(SmallJsonFile.Read(Path.Combine(_dir, "no-folder"), "none.json", Name));
    }
}
