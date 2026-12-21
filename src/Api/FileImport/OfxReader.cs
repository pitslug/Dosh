using System.Text;
using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.FileImport;

/// <summary>
/// Reading OFX, version 2 (XML) and version 1 (SGML, elements left open), by a small tolerant tag reader that resolves no
/// DTD or entity beyond the five standard ones (docs/SPEC.md 4.31 "Reading a file"). Read are only each <c>STMTTRN</c>'s
/// <c>DTPOSTED</c>, <c>TRNAMT</c>, <c>NAME</c> and <c>MEMO</c>, and <c>CURDEF</c>; the account aggregates, ids and balances
/// are passed over and never kept.
/// </summary>
internal static class OfxReader
{
    private sealed class Transaction
    {
        public string? Posted, Amount, Name, Memo;
    }

    /// <summary>An <c>OFXHEADER</c> header or an <c>&lt;OFX&gt;</c> element.</summary>
    public static bool Looks(string text) =>
        text.AsSpan().TrimStart().StartsWith("OFXHEADER", StringComparison.OrdinalIgnoreCase) || OfxElement(text) >= 0;

    public static BankFileRead Read(string text)
    {
        var start = OfxElement(text);
        if (start < 0) throw BankFileReader.Unreadable();

        var transactions = new List<Transaction>();
        Transaction? current = null;
        var statements = 0;
        var lists = 0;
        var at = start;
        while (at < text.Length)
        {
            var open = text.IndexOf('<', at);
            if (open < 0) break;
            if (string.CompareOrdinal(text, open, "<!--", 0, 4) == 0)
            {
                var end = text.IndexOf("-->", open + 4, StringComparison.Ordinal);
                if (end < 0) break;
                at = end + 3;
                continue;
            }
            if (string.CompareOrdinal(text, open, Cdata, 0, Cdata.Length) == 0)
            {
                var end = text.IndexOf("]]>", open + Cdata.Length, StringComparison.Ordinal);
                if (end < 0) break;
                at = end + 3;
                continue;
            }
            var close = text.IndexOf('>', open + 1);
            if (close < 0) break;
            at = close + 1;
            var tag = text.AsSpan(open + 1, close - open - 1).Trim();
            if (tag.Length == 0 || tag[0] is '?' or '!') continue;

            var closing = tag[0] == '/';
            if (closing) tag = tag[1..].TrimStart();
            var nameEnd = 0;
            while (nameEnd < tag.Length && !char.IsWhiteSpace(tag[nameEnd]) && tag[nameEnd] != '/') nameEnd++;
            var name = tag[..nameEnd].ToString().ToUpperInvariant();

            if (closing)
            {
                if (name is "STMTTRN" or "BANKTRANLIST" or "STMTRS" or "CCSTMTRS") current = null;
                continue;
            }

            switch (name)
            {
                case "STMTRS":
                case "CCSTMTRS":
                    current = null;
                    if (++statements > 1) throw BankFileReader.ManyAccounts();
                    break;
                case "BANKTRANLIST":
                    current = null;
                    if (++lists > 1) throw BankFileReader.ManyAccounts();
                    break;
                case "CURDEF":
                    var currency = BankFileText.Shown(Value(text, at));
                    if (currency.Length > 0 && !string.Equals(currency, "AUD", StringComparison.OrdinalIgnoreCase))
                    {
                        throw ApiProblem.BadInput($"This file is in {currency}, not Australian dollars. Only Australian dollar accounts can be imported.",
                            BankFileCodes.Currency);
                    }
                    break;
                case "STMTTRN":
                    current = new Transaction();
                    transactions.Add(current);
                    if (transactions.Count > BankFileReader.MaxRows) throw BankFileReader.TooLarge();
                    break;
                case "DTPOSTED" when current is not null: current.Posted ??= Value(text, at); break;
                case "TRNAMT" when current is not null: current.Amount ??= Value(text, at); break;
                case "NAME" when current is not null: current.Name ??= Value(text, at); break;
                case "MEMO" when current is not null: current.Memo ??= Value(text, at); break;
            }
        }

        var rows = new List<BankFileRow>(transactions.Count);
        var zero = 0;
        for (var i = 0; i < transactions.Count; i++)
        {
            var t = transactions[i];
            var place = i + 1;
            if (string.IsNullOrWhiteSpace(t.Posted)) throw Row(place, "it has no date.");
            switch (BankFileValues.OfxDate(t.Posted, out var date))
            {
                case ValueRead.NotRead: throw Row(place, $"\"{BankFileText.Shown(t.Posted)}\" is not a date.");
                case ValueRead.OutOfBounds: throw Row(place, $"\"{BankFileText.Shown(t.Posted)}\" is before 1900 or after 2999.");
            }
            if (string.IsNullOrWhiteSpace(t.Amount)) throw Row(place, "it has no amount.");
            switch (BankFileValues.Amount(t.Amount, out var cents))
            {
                case ValueRead.NotRead: throw Row(place, $"\"{BankFileText.Shown(t.Amount)}\" is not an amount.");
                case ValueRead.OutOfBounds: throw Row(place, $"its amount {AmountBounds.BeyondWords}");
            }
            if (cents == 0)
            {
                zero++;
                continue;
            }

            var name = BankFileText.Stored(t.Name, FieldLimits.Name);
            var payee = name.Length > 0 ? name : BankFileText.Stored(t.Memo, FieldLimits.Name);
            var memo = name.Length > 0 ? BankFileText.Stored(t.Memo, FieldLimits.Memo) : "";
            rows.Add(new BankFileRow(place, date, cents, payee, memo.Length == 0 ? null : memo));
        }
        if (rows.Count == 0) throw BankFileReader.NoRows();
        return new BankFileRead(BankFileFormat.Ofx, rows, zero, null, false, null, Array.Empty<IReadOnlyList<string>>());
    }

    private static ApiProblem Row(int place, string what) =>
        ApiProblem.BadInput($"Transaction {place} in this file could not be read: {what}", BankFileCodes.Unreadable);

    /// <summary>Where the <c>&lt;OFX&gt;</c> element starts (any case, possibly with attributes), or -1.</summary>
    private static int OfxElement(string text)
    {
        var from = 0;
        while (true)
        {
            var at = text.IndexOf("<OFX", from, StringComparison.OrdinalIgnoreCase);
            if (at < 0 || at + 4 >= text.Length) return -1;
            var next = text[at + 4];
            if (next == '>' || char.IsWhiteSpace(next)) return at;
            from = at + 4;
        }
    }

    private const string Cdata = "<![CDATA[";

    /// <summary>An element's text: a CDATA section as it is, otherwise everything up to the next tag, with the five standard
    /// entities and numeric character references (<c>&amp;#39;</c>, <c>&amp;#x27;</c>) decoded. A reference that names no
    /// character (a surrogate, past U+10FFFF, NUL, or no digits) stays as the text it is.</summary>
    private static string Value(string text, int from)
    {
        var first = from;
        while (first < text.Length && char.IsWhiteSpace(text[first])) first++;
        if (string.CompareOrdinal(text, first, Cdata, 0, Cdata.Length) == 0)
        {
            var start = first + Cdata.Length;
            var stop = text.IndexOf("]]>", start, StringComparison.Ordinal);
            return text[start..(stop < 0 ? text.Length : stop)];
        }
        var end = text.IndexOf('<', from);
        var raw = text.AsSpan(from, (end < 0 ? text.Length : end) - from);
        if (raw.IndexOf('&') < 0) return raw.ToString();
        var value = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '&')
            {
                var rest = raw[i..];
                var decoded = rest.StartsWith("&amp;") ? ('&', 5) : rest.StartsWith("&lt;") ? ('<', 4) : rest.StartsWith("&gt;") ? ('>', 4)
                    : rest.StartsWith("&quot;") ? ('"', 6) : rest.StartsWith("&apos;") ? ('\'', 6) : ('\0', 0);
                if (decoded.Item2 > 0)
                {
                    value.Append(decoded.Item1);
                    i += decoded.Item2 - 1;
                    continue;
                }
                if (NumericReference(rest) is ({ } named, var length))
                {
                    value.Append(named);
                    i += length - 1;
                    continue;
                }
            }
            value.Append(raw[i]);
        }
        return value.ToString();
    }

    /// <summary>
    /// The character a reference at the start of <paramref name="rest"/> names (<c>&amp;#</c> and up to seven decimal digits,
    /// or <c>&amp;#x</c> and up to six hex digits, then <c>;</c>) and the reference's length, or (null, 0).
    /// </summary>
    private static (string? Text, int Length) NumericReference(ReadOnlySpan<char> rest)
    {
        if (rest.Length < 4 || rest[1] != '#') return (null, 0);
        var hex = rest[2] is 'x' or 'X';
        var digits = hex ? 3 : 2;
        var end = rest.IndexOf(';');
        var span = end < 0 ? default : rest[digits..end];
        if (span.IsEmpty || span.Length > (hex ? 6 : 7)) return (null, 0);
        var style = hex ? System.Globalization.NumberStyles.AllowHexSpecifier : System.Globalization.NumberStyles.None;
        if (!int.TryParse(span, style, System.Globalization.CultureInfo.InvariantCulture, out var code)) return (null, 0);
        if (code is <= 0 or > 0x10FFFF || code is >= 0xD800 and <= 0xDFFF) return (null, 0);
        return (char.ConvertFromUtf32(code), end + 1);
    }
}
