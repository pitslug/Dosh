using System.Text.Json;
using Budgeting.Api.FileImport;
using static Budgeting.Api.Tests.FileImport.BankFileReaderKit;

namespace Budgeting.Api.Tests.FileImport;

/// <summary>Reading OFX exports, version 2 (XML) and version 1 (SGML) (docs/SPEC.md 4.31 "Reading a file").</summary>
public class BankFileReaderOfxTests
{
    [Fact]
    public void An_OFX_2_card_statement_on_one_line_reads_its_transactions_with_the_memo_as_the_payee()
    {
        var read = Read(Ofx2Card);

        Assert.Equal(BankFileFormat.Ofx, read.Format);
        Assert.Equal(new[]
        {
            new BankFileRow(1, new DateOnly(2026, 12, 15), -2531, "ONLINE STORE EXAMPLE & CO SAN FRANCISCO", null),
            new BankFileRow(2, new DateOnly(2026, 12, 9), 20000, "PAYMENT RECEIVED THANK YOU", null),
        }, read.Rows);
        Assert.Equal(1, read.ZeroSkipped);
        Assert.Null(read.Columns);
        Assert.False(read.ColumnsGuessed);
        Assert.Null(read.ColumnsProblem);
        Assert.Empty(read.FirstLines);
    }

    [Fact]
    public void Columns_given_for_an_OFX_file_are_not_used()
    {
        var read = Read(Ofx2Card, Columns(0, 1, 2));

        Assert.Null(read.Columns);
        Assert.Equal(2, read.Rows.Count);
    }

    [Fact]
    public void An_OFX_1_statement_takes_the_payee_from_NAME_and_the_memo_from_MEMO_and_else_the_payee_from_MEMO()
    {
        var read = Read(Ofx1Everyday);

        Assert.Equal(BankFileFormat.Ofx, read.Format);
        Assert.Equal(new[]
        {
            new BankFileRow(1, new DateOnly(2026, 12, 14), -1250, "CORNER GROCER", "CARD PURCHASE EXAMPLEVILLE"),
            new BankFileRow(2, new DateOnly(2026, 12, 13), 150000, "SALARY MADEUP", null),
            new BankFileRow(3, new DateOnly(2026, 12, 12), -420, "ONLY A MEMO", null),
        }, read.Rows);
    }

    [Theory]
    [InlineData("4999888877776666")]
    [InlineData("FITIDSECRET")]
    [InlineData("1234.56")]
    [InlineData("-123456")]
    [InlineData("8765")]
    public void Nothing_of_the_card_number_the_FITID_or_the_balances_is_in_what_the_reader_gives(string secret)
    {
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(Read(Ofx2Card)));
    }

    [Theory]
    [InlineData("11223344")]
    [InlineData("777666")]
    [InlineData("555444")]
    [InlineData("FITIDSECRET")]
    [InlineData("1483")]
    public void Nothing_of_the_account_number_BSB_FITID_or_balance_is_in_what_the_reader_gives(string secret)
    {
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(Read(Ofx1Everyday)));
    }

    [Fact]
    public void An_OFX_element_with_no_header_is_still_OFX()
    {
        var read = Read("<OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><CURDEF>AUD</CURDEF><BANKTRANLIST>" +
            "<STMTTRN><DTPOSTED>20261201</DTPOSTED><TRNAMT>-1.00</TRNAMT><NAME>A &lt;B&gt; &quot;C&quot; &apos;D&apos;</NAME></STMTTRN>" +
            "</BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>");

        Assert.Equal(BankFileFormat.Ofx, read.Format);
        Assert.Equal("A <B> \"C\" 'D'", Assert.Single(read.Rows).PayeeText);
    }

    [Fact]
    public void Lower_case_tags_read()
    {
        var read = Read("<ofx><stmtrs><curdef>AUD</curdef><banktranlist><stmttrn><dtposted>20261201<trnamt>-1.00<name>Shop</stmttrn></banktranlist></stmtrs></ofx>");

        Assert.Equal(-100, Assert.Single(read.Rows).AmountCents);
    }

    [Fact]
    public void An_OFX_file_in_another_currency_is_refused()
    {
        AssertRefusal(Refused(Ofx2Card.Replace("<CURDEF>AUD", "<CURDEF>USD")), BankFileCodes.Currency,
            "This file is in USD, not Australian dollars. Only Australian dollar accounts can be imported.");
        AssertRefusal(Refused(Ofx1Everyday.Replace("<CURDEF>AUD", "<CURDEF>NZD")), BankFileCodes.Currency,
            "This file is in NZD, not Australian dollars. Only Australian dollar accounts can be imported.");
    }

    [Fact]
    public void An_OFX_file_holding_more_than_one_statement_is_refused()
    {
        var two = Ofx1Everyday.Replace("</STMTTRNRS>", "</STMTTRNRS><STMTTRNRS><STMTRS><CURDEF>AUD<BANKTRANLIST></BANKTRANLIST></STMTRS></STMTTRNRS>");
        var cardAndBank = Ofx2Card.Replace("</CCSTMTRS>", "</CCSTMTRS><STMTRS><CURDEF>AUD</CURDEF></STMTRS>");
        var twoLists = Ofx1Everyday.Replace("</BANKTRANLIST>", "</BANKTRANLIST><BANKTRANLIST></BANKTRANLIST>");

        foreach (var file in new[] { two, cardAndBank, twoLists })
        {
            AssertRefusal(Refused(file), BankFileCodes.ManyAccounts, "This file holds more than one account. Export one account at a time.");
        }
    }

    [Theory]
    [InlineData("<DTPOSTED>20261213", "<DTPOSTED>2026AB13", "Transaction 2 in this file could not be read: \"2026AB13\" is not a date.")]
    [InlineData("<DTPOSTED>20261213", "<DTPOSTED>20261332", "Transaction 2 in this file could not be read: \"20261332\" is not a date.")]
    [InlineData("<DTPOSTED>20261213", "<DTPOSTED>18991231", "Transaction 2 in this file could not be read: \"18991231\" is before 1900 or after 2999.")]
    [InlineData("<DTPOSTED>20261213", "<DTPOSTED>00000101", "Transaction 2 in this file could not be read: \"00000101\" is before 1900 or after 2999.")]
    [InlineData("<DTPOSTED>20261213", "<DTX>20261213", "Transaction 2 in this file could not be read: it has no date.")]
    [InlineData("<TRNAMT>1500.00", "<TRNAMT>abc", "Transaction 2 in this file could not be read: \"abc\" is not an amount.")]
    [InlineData("<TRNAMT>1500.00", "<TRNAMT>", "Transaction 2 in this file could not be read: it has no amount.")]
    [InlineData("<TRNAMT>1500.00", "<TRNAMTX>1", "Transaction 2 in this file could not be read: it has no amount.")]
    [InlineData("<TRNAMT>1500.00", "<TRNAMT>99999999999.00", "Transaction 2 in this file could not be read: its amount is beyond the largest amount the app can hold.")]
    public void An_OFX_transaction_that_does_not_read_is_refused_by_its_place(string from, string to, string words)
    {
        AssertRefusal(Refused(Ofx1Everyday.Replace(from, to)), BankFileCodes.Unreadable, words);
    }

    [Fact]
    public void An_OFX_file_with_no_transactions_has_no_transactions()
    {
        var none = "<OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><CURDEF>AUD</CURDEF><BANKTRANLIST></BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>";

        AssertRefusal(Refused(none), BankFileCodes.NoRows, "This file has no transactions.");
    }

    [Fact]
    public void An_OFX_header_with_no_OFX_element_cannot_be_read()
    {
        AssertRefusal(Refused("OFXHEADER:100\r\nDATA:OFXSGML\r\n"), BankFileCodes.Unreadable,
            "This file could not be read. Choose a CSV or OFX file exported from your bank.");
    }

    [Fact]
    public void An_OFX_file_with_more_than_twenty_thousand_transactions_is_too_large()
    {
        var rows = string.Concat(Enumerable.Repeat("<STMTTRN><DTPOSTED>20261201<TRNAMT>-1.00</STMTTRN>", BankFileReader.MaxRows + 1));

        AssertRefusal(Refused($"<OFX><STMTRS><CURDEF>AUD<BANKTRANLIST>{rows}</BANKTRANLIST></STMTRS></OFX>"), BankFileCodes.TooLarge,
            "This file has more than 20,000 transactions. Export fewer days at a time.");
    }

    [Fact]
    public void A_byte_order_mark_before_an_OFX_file_is_skipped()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(System.Text.Encoding.UTF8.GetBytes(Ofx1Everyday)).ToArray();

        Assert.Equal(BankFileFormat.Ofx, BankFileReader.Read(bytes, null).Format);
    }

    [Fact]
    public void Windows_1252_bytes_in_an_OFX_1_file_read_as_Windows_1252()
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(Ofx1Everyday.Replace("<NAME>CORNER GROCER", "<NAME>CAF? GROCER"));
        var at = System.Text.Encoding.ASCII.GetString(bytes).IndexOf("CAF?", StringComparison.Ordinal) + 3;
        bytes[at] = 0xC9;

        Assert.Equal("CAF\u00c9 GROCER", BankFileReader.Read(bytes, null).Rows[0].PayeeText);
    }

    [Fact]
    public void CDATA_values_are_read()
    {
        var read = Read("<OFX><STMTRS><CURDEF>AUD</CURDEF><BANKTRANLIST><STMTTRN><DTPOSTED>20261201</DTPOSTED><TRNAMT>-1.00</TRNAMT>" +
            "<NAME><![CDATA[A > B & <C>]]></NAME></STMTTRN></BANKTRANLIST></STMTRS></OFX>");

        Assert.Equal("A > B & <C>", Assert.Single(read.Rows).PayeeText);
    }

    [Theory]
    [InlineData("Bob&#39;s Shop", "Bob's Shop")]
    [InlineData("Bob&#x27;s Shop", "Bob's Shop")]
    [InlineData("Caf&#233; &amp; Co", "Caf\u00e9 & Co")]
    [InlineData("Hot &#x1F525; Deals", "Hot \U0001F525 Deals")]
    [InlineData("Odd &#; &#x; &#55296; &#1114112; &#12345678901; Ref", "Odd &#; &#x; &#55296; &#1114112; &#12345678901; Ref")]
    public void Numeric_character_references_are_decoded_and_any_that_name_no_character_stay_as_text(string written, string read)
    {
        var rows = Read("<OFX><STMTRS><CURDEF>AUD</CURDEF><BANKTRANLIST><STMTTRN><DTPOSTED>20261201</DTPOSTED><TRNAMT>-1.00</TRNAMT>" +
            "<NAME>" + written + "</NAME></STMTTRN></BANKTRANLIST></STMTRS></OFX>").Rows;

        Assert.Equal(read, Assert.Single(rows).PayeeText);
    }

    [Fact]
    public void An_OFX_amount_with_zero_decimals_beyond_two_reads()
    {
        Assert.Equal(-500, Read(Ofx2Card.Replace("<TRNAMT>-25.31", "<TRNAMT>-5.000")).Rows[0].AmountCents);
    }
}
