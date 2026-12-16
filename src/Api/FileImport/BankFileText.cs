using System.Text;
using Budgeting.Api.BankFeed;

namespace Budgeting.Api.FileImport;

/// <summary>Turning a bank file's bytes into text and lines, and its values into stored text (docs/SPEC.md 4.31 "Reading a file").</summary>
internal static class BankFileText
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Windows-1252's characters for 0x80 to 0x9F; every other byte is the Latin-1 character of the same number. The five
    /// bytes 1252 leaves undefined keep their control character, which cleaning removes.
    /// </summary>
    private static readonly char[] High1252 =
    {
        '\u20ac', '\u0081', '\u201a', '\u0192', '\u201e', '\u2026', '\u2020', '\u2021',
        '\u02c6', '\u2030', '\u0160', '\u2039', '\u0152', '\u008D', '\u017d', '\u008F',
        '\u0090', '\u2018', '\u2019', '\u201c', '\u201d', '\u2022', '\u2013', '\u2014',
        '\u02dc', '\u2122', '\u0161', '\u203a', '\u0153', '\u009D', '\u017e', '\u0178',
    };

    /// <summary>UTF-8, without its byte order mark; bytes that are not valid UTF-8 are read as Windows-1252.</summary>
    public static string Decode(ReadOnlySpan<byte> file)
    {
        if (file.Length >= 3 && file[0] == 0xEF && file[1] == 0xBB && file[2] == 0xBF) file = file[3..];
        try
        {
            return StrictUtf8.GetString(file);
        }
        catch (DecoderFallbackException)
        {
            var chars = new char[file.Length];
            for (var i = 0; i < file.Length; i++)
            {
                var b = file[i];
                chars[i] = b is >= 0x80 and <= 0x9F ? High1252[b - 0x80] : (char)b;
            }
            return new string(chars);
        }
    }

    /// <summary>The file's lines split at CRLF, LF or CR, each with its 1-based line number; blank lines are left out.</summary>
    public static List<(int Number, string Text)> Lines(string text)
    {
        var lines = new List<(int, string)>();
        var number = 1;
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] is not ('\r' or '\n')) continue;
            var line = text[start..i];
            if (!string.IsNullOrWhiteSpace(line)) lines.Add((number, line));
            number++;
            if (i < text.Length - 1 && text[i] == '\r' && text[i + 1] == '\n') i++;
            start = i + 1;
        }
        return lines;
    }

    /// <summary>Text as it is stored: cleaned as bank feed text is, then cut to <paramref name="max"/> characters.</summary>
    public static string Stored(string? text, int max) => Cut(FeedRows.Clean(text) ?? "", max);

    /// <summary>A value as words quote it: cleaned and at most 40 characters.</summary>
    public static string Shown(string text) => Stored(text, 40);

    /// <summary>At most <paramref name="max"/> characters, never ending half way through a surrogate pair.</summary>
    private static string Cut(string text, int max)
    {
        if (text.Length <= max) return text;
        var length = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
        return text[..length].TrimEnd();
    }
}
