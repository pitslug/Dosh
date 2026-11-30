using System.Text;
using Budgeting.Api.Auth;

namespace Budgeting.Api.Tests.Auth;

/// <summary>The kind of an uploaded image is decided from its bytes alone (docs/SPEC.md 4.1c).</summary>
public class ImageKindsTests
{
    public static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52];
    public static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00];
    public static readonly byte[] WebP = [.. "RIFF"u8, 0x24, 0x00, 0x00, 0x00, .. "WEBPVP8 "u8, 0x00, 0x00];
    public const string Svg = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 20 20"><circle cx="10" cy="10" r="8"/></svg>""";

    private static string? Detect(string text) => ImageKinds.Detect(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void A_png_signature_is_a_png() => Assert.Equal("image/png", ImageKinds.Detect(Png));

    [Fact]
    public void A_jpeg_signature_is_a_jpeg() => Assert.Equal("image/jpeg", ImageKinds.Detect(Jpeg));

    [Fact]
    public void A_riff_webp_header_is_a_webp() => Assert.Equal("image/webp", ImageKinds.Detect(WebP));

    [Fact]
    public void A_riff_file_that_is_not_webp_is_refused() =>
        Assert.Null(ImageKinds.Detect([.. "RIFF"u8, 0x24, 0x00, 0x00, 0x00, .. "WAVEfmt "u8]));

    [Fact]
    public void Text_whose_first_element_is_svg_is_an_svg() => Assert.Equal("image/svg+xml", Detect(Svg));

    [Fact]
    public void An_svg_may_start_with_a_byte_order_mark_an_xml_declaration_comments_and_a_doctype()
    {
        var text = "﻿<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!-- made by hand -->\n"
            + "<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\" [ <!ENTITY a \"b\"> ]>\n"
            + "  <!-- another -->\r\n<svg\n width=\"20\"/>";
        Assert.Equal("image/svg+xml", Detect(text));
    }

    [Fact]
    public void An_empty_svg_element_closed_at_once_is_an_svg() => Assert.Equal("image/svg+xml", Detect("<svg/>"));

    [Theory]
    [InlineData("<html><body><svg></svg></body></html>")]
    [InlineData("<!DOCTYPE html><html><svg/></html>")]
    [InlineData("<svgx xmlns=\"http://www.w3.org/2000/svg\"/>")]
    [InlineData("<SVG/>")]
    [InlineData("<svg:svg xmlns:svg=\"http://www.w3.org/2000/svg\"/>")]
    [InlineData("hello <svg/>")]
    [InlineData("<?xml-stylesheet href=\"x.css\"?><svg/>")]
    [InlineData("<!-- never closed <svg/>")]
    [InlineData("<svg")]
    [InlineData("just some text")]
    [InlineData("")]
    public void Text_whose_first_element_is_not_svg_is_refused(string text) => Assert.Null(Detect(text));

    [Fact]
    public void An_svg_that_is_not_valid_utf8_is_refused() =>
        Assert.Null(ImageKinds.Detect([.. "<svg>"u8, 0xC3, 0x28, .. "</svg>"u8]));

    [Fact]
    public void A_truncated_signature_is_refused()
    {
        Assert.Null(ImageKinds.Detect(Png[..7]));
        Assert.Null(ImageKinds.Detect(Jpeg[..2]));
        Assert.Null(ImageKinds.Detect(WebP[..11]));
    }
}
