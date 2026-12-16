using System.Text;
using Budgeting.Api.FileImport;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.Tests.FileImport;

/// <summary>Helpers for the bank file reader's tests. Every file here is made up: no real names, numbers or banks.</summary>
internal static class BankFileReaderKit
{
    public static BankFileRead Read(string text, CsvColumns? columns = null) =>
        BankFileReader.Read(Encoding.UTF8.GetBytes(text), columns);

    public static ApiProblem Refused(string text, CsvColumns? columns = null) =>
        Refused(Encoding.UTF8.GetBytes(text), columns);

    public static ApiProblem Refused(byte[] bytes, CsvColumns? columns = null) =>
        Assert.Throws<ApiProblem>(() => BankFileReader.Read(bytes, columns));

    public static void AssertRefusal(ApiProblem problem, string code, string words)
    {
        Assert.Equal(400, problem.Status);
        Assert.Equal(code, problem.Code);
        Assert.Equal(words, problem.Message);
    }

    public static CsvColumns Columns(int date, int? amount, int description, DateOrder order = DateOrder.DayMonthYear,
        bool headings = false, int? @out = null, int? @in = null, int? note = null, bool reverse = false, int width = 3) =>
        new(headings, date, amount, @out, @in, description, note, order, reverse, width);

    /// <summary>An everyday account's export: no heading row, day/month/year, the amount quoted with its sign, the
    /// description unquoted (holding commas) and last, newest first, LF line ends and trailing blank lines.</summary>
    public const string Everyday =
        "15/12/2026,\"-12.50\",CORNER GROCER 0421, EXAMPLEVILLE AU\n" +
        "14/12/2026,\"+1500.00\",SALARY MADEUP PTY LTD\n" +
        "13/12/2026,\"-4.20\",TRANSFER TO SAVINGS, REF 99, THANK YOU\n" +
        "12/12/2026,\"+0.00\",INTEREST\n" +
        "1/12/2026,\"-1,234.56\",RENT EXAMPLE REALTY\n" +
        "\n\n";

    /// <summary>A card's export: foreign currency text in the description.</summary>
    public const string Card =
        "10/12/2026,\"-25.31\",ONLINE STORE EXAMPLE SAN FRANCISCO US ## 16.00 USD @ 0.6322\n" +
        "09/12/2026,\"+200.00\",PAYMENT RECEIVED, THANK YOU\n" +
        "08/12/2026,\"-0.95\",INTERNATIONAL TRANSACTION FEE\n";

    /// <summary>A loan's export: interest below zero, a repayment above.</summary>
    public const string Loan =
        "01/12/2026,\"-812.44\",INTEREST CHARGED\n" +
        "28/11/2026,\"+1000.00\",REPAYMENT FROM EVERYDAY\n";

    /// <summary>Headings, year-month-day, and Out and In columns beside a balance.</summary>
    public const string OutIn =
        "Date,Description,Debit,Credit,Balance\n" +
        "2026-12-01,Coffee Place,4.50,,995.50\n" +
        "2026-12-02,Pay Day Example,,\"1,234.56\",\"2,230.06\"\n" +
        "2026-12-03,Bookshop Example,$20.00,,\"2,210.06\"\n";

    /// <summary>An OFX 2 card statement on one line: MEMO only, no NAME, a long DTPOSTED, CHECKNUM 0.0, balances, and the
    /// card number in CCACCTFROM, which nothing may read.</summary>
    public const string Ofx2Card =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?><?OFX OFXHEADER=\"200\" VERSION=\"211\" SECURITY=\"NONE\" OLDFILEUID=\"NONE\" NEWFILEUID=\"NONE\"?>" +
        "<OFX><SIGNONMSGSRSV1><SONRS><STATUS><CODE>0</CODE><SEVERITY>INFO</SEVERITY></STATUS><DTSERVER>20261216093000</DTSERVER><LANGUAGE>ENG</LANGUAGE></SONRS></SIGNONMSGSRSV1>" +
        "<CREDITCARDMSGSRSV1><CCSTMTTRNRS><TRNUID>1</TRNUID><STATUS><CODE>0</CODE><SEVERITY>INFO</SEVERITY></STATUS>" +
        "<CCSTMTRS><CURDEF>AUD</CURDEF><CCACCTFROM><ACCTID>4999888877776666</ACCTID></CCACCTFROM>" +
        "<BANKTRANLIST><DTSTART>20261201000000</DTSTART><DTEND>20261215000000</DTEND>" +
        "<STMTTRN><TRNTYPE>DEBIT</TRNTYPE><DTPOSTED>20261215000000</DTPOSTED><TRNAMT>-25.31</TRNAMT><FITID>FITIDSECRET01</FITID><CHECKNUM>0.0</CHECKNUM><MEMO>ONLINE STORE EXAMPLE &amp; CO SAN FRANCISCO</MEMO></STMTTRN>" +
        "<STMTTRN><TRNTYPE>CREDIT</TRNTYPE><DTPOSTED>20261209000000</DTPOSTED><TRNAMT>200.00</TRNAMT><FITID>FITIDSECRET02</FITID><CHECKNUM>0.0</CHECKNUM><MEMO>PAYMENT RECEIVED THANK YOU</MEMO></STMTTRN>" +
        "<STMTTRN><TRNTYPE>DEBIT</TRNTYPE><DTPOSTED>20261208000000</DTPOSTED><TRNAMT>0.00</TRNAMT><FITID>FITIDSECRET03</FITID><CHECKNUM>0.0</CHECKNUM><MEMO>ZERO</MEMO></STMTTRN>" +
        "</BANKTRANLIST><LEDGERBAL><BALAMT>-1234.56</BALAMT><DTASOF>20261216000000</DTASOF></LEDGERBAL>" +
        "<AVAILBAL><BALAMT>8765.44</BALAMT><DTASOF>20261216000000</DTASOF></AVAILBAL></CCSTMTRS></CCSTMTTRNRS></CREDITCARDMSGSRSV1></OFX>";

    /// <summary>An OFX 1 (SGML) everyday account statement with NAME and MEMO, elements left open, CRLF line ends.</summary>
    public static readonly string Ofx1Everyday = string.Join("\r\n",
        "OFXHEADER:100", "DATA:OFXSGML", "VERSION:102", "SECURITY:NONE", "ENCODING:USASCII", "CHARSET:1252",
        "COMPRESSION:NONE", "OLDFILEUID:NONE", "NEWFILEUID:NONE", "",
        "<OFX>", "<SIGNONMSGSRSV1>", "<SONRS>", "<STATUS>", "<CODE>0", "<SEVERITY>INFO", "</STATUS>",
        "<DTSERVER>20261216", "<LANGUAGE>ENG", "</SONRS>", "</SIGNONMSGSRSV1>",
        "<BANKMSGSRSV1>", "<STMTTRNRS>", "<TRNUID>1", "<STATUS>", "<CODE>0", "<SEVERITY>INFO", "</STATUS>",
        "<STMTRS>", "<CURDEF>AUD",
        "<BANKACCTFROM>", "<BANKID>777666", "<BRANCHID>555444", "<ACCTID>11223344", "<ACCTTYPE>CHECKING", "</BANKACCTFROM>",
        "<BANKTRANLIST>", "<DTSTART>20261201", "<DTEND>20261215",
        "<STMTTRN>", "<TRNTYPE>DEBIT", "<DTPOSTED>20261214120000[+10:AEST]", "<TRNAMT>-12.50", "<FITID>FITIDSECRET11",
        "<NAME>CORNER GROCER", "<MEMO>CARD PURCHASE EXAMPLEVILLE", "</STMTTRN>",
        "<STMTTRN>", "<TRNTYPE>CREDIT", "<DTPOSTED>20261213", "<TRNAMT>1500.00", "<FITID>FITIDSECRET12",
        "<NAME>SALARY MADEUP", "</STMTTRN>",
        "<STMTTRN>", "<TRNTYPE>DEBIT", "<DTPOSTED>20261212", "<TRNAMT>-4.20", "<FITID>FITIDSECRET13",
        "<MEMO>ONLY A MEMO", "</STMTTRN>",
        "</BANKTRANLIST>",
        "<LEDGERBAL>", "<BALAMT>1483.30", "<DTASOF>20261216", "</LEDGERBAL>",
        "</STMTRS>", "</STMTTRNRS>", "</BANKMSGSRSV1>", "</OFX>", "");
}
