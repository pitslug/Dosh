using System.Text;

namespace Budgeting.Api.Auth;

/// <summary>
/// Decides the kind of an uploaded image from its bytes alone (docs/SPEC.md 4.1c), never from a request header or a
/// file name. PNG, JPEG and WebP are recognised by their signatures. SVG is UTF-8 text, with an optional byte-order
/// mark, XML declaration, comments and doctype, whose first element is <c>svg</c>. Anything else is not an image here.
/// </summary>
public static class ImageKinds
{
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string WebP = "image/webp";
    public const string Svg = "image/svg+xml";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The content type for <paramref name="bytes"/>, or null if they are none of the four kinds.</summary>
    public static string? Detect(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return Png;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return Jpeg;
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8)) return WebP;
        return IsSvg(bytes) ? Svg : null;
    }

    private static bool IsSvg(ReadOnlySpan<byte> bytes)
    {
        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        var i = text.StartsWith('﻿') ? 1 : 0;
        // The XML declaration may only come first, before any space or comment.
        if (string.CompareOrdinal(text, i, "<?xml", 0, 5) == 0 && i + 5 < text.Length && IsXmlSpace(text[i + 5]))
        {
            var end = text.IndexOf("?>", i, StringComparison.Ordinal);
            if (end < 0) return false;
            i = end + 2;
        }

        while (true)
        {
            while (i < text.Length && IsXmlSpace(text[i])) i++;
            if (Follows(text, i, "<!--"))
            {
                var end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (end < 0) return false;
                i = end + 3;
            }
            else if (Follows(text, i, "<!DOCTYPE"))
            {
                var end = DoctypeEnd(text, i + 9);
                if (end < 0) return false;
                i = end + 1;
            }
            else break;
        }

        // The first element must be exactly "svg": the name ends at a space, '>' or '/'.
        return Follows(text, i, "<svg") && i + 4 < text.Length && (IsXmlSpace(text[i + 4]) || text[i + 4] is '>' or '/');
    }

    /// <summary>The index of the '>' that closes a doctype, skipping an internal subset in square brackets and quoted text.</summary>
    private static int DoctypeEnd(string text, int i)
    {
        var depth = 0;
        for (; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '"' or '\'':
                    var close = text.IndexOf(text[i], i + 1);
                    if (close < 0) return -1;
                    i = close;
                    break;
                case '[': depth++; break;
                case ']': depth--; break;
                case '>' when depth <= 0: return i;
            }
        }
        return -1;
    }

    private static bool Follows(string text, int i, string token) => string.CompareOrdinal(text, i, token, 0, token.Length) == 0;

    private static bool IsXmlSpace(char c) => c is ' ' or '\t' or '\r' or '\n';
}
