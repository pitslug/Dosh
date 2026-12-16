using System.Text;
using Budgeting.Api.Accounts;
using Budgeting.Api.FileImport;
using Budgeting.Api.Infrastructure;
using static Budgeting.Api.Tests.FileImport.BankFileReaderKit;

namespace Budgeting.Api.Tests.FileImport;

/// <summary>
/// The reader throws nothing but a refusal (<see cref="ApiProblem"/>) whatever bytes it is given, and every row it gives
/// keeps the contract: a non-zero bounded amount, a date within the bounds, text within the field limits.
/// </summary>
public class BankFileReaderFuzzTests
{
    private static readonly string[] Samples = { Everyday, Card, Loan, OutIn, Ofx2Card, Ofx1Everyday };

    private static readonly CsvColumns?[] SomeColumns =
    {
        null,
        Columns(0, 1, 2),
        Columns(0, null, 1, DateOrder.YearMonthDay, headings: true, @out: 2, @in: 3, width: 5),
        Columns(0, 1, 2, DateOrder.MonthDayYear, note: 3, reverse: true, width: 4),
        Columns(5, 7, 9, width: 10),
        Columns(int.MaxValue, 1, 2),
        Columns(0, null, 2, @out: int.MaxValue, @in: 1),
    };

    private static void ReadsOrRefuses(byte[] bytes, CsvColumns? columns)
    {
        BankFileRead read;
        try
        {
            read = BankFileReader.Read(bytes, columns);
        }
        catch (ApiProblem problem)
        {
            Assert.Equal(400, problem.Status);
            Assert.NotNull(problem.Code);
            return;
        }
        Assert.True(read.ColumnsProblem is null || read.Rows.Count == 0);
        foreach (var row in read.Rows)
        {
            Assert.NotEqual(0, row.AmountCents);
            Assert.True(AmountBounds.Holds(row.AmountCents));
            Assert.InRange(row.Date, DateBounds.Min, DateBounds.Max);
            Assert.True(row.PayeeText.Length <= FieldLimits.Name);
            Assert.True(row.Memo is null || row.Memo.Length <= FieldLimits.Memo);
        }
        Assert.True(read.FirstLines.Count <= 5);
    }

    [Fact]
    public void Every_truncation_of_every_sample_reads_or_is_refused()
    {
        foreach (var sample in Samples)
        {
            var bytes = Encoding.UTF8.GetBytes(sample);
            for (var length = 0; length <= bytes.Length; length++)
            {
                ReadsOrRefuses(bytes[..length], null);
                ReadsOrRefuses(bytes[..length], Columns(0, 1, 2));
            }
        }
    }

    [Fact]
    public void Random_bytes_read_or_are_refused()
    {
        var random = new Random(4031);
        for (var i = 0; i < 400; i++)
        {
            var bytes = new byte[random.Next(0, 600)];
            random.NextBytes(bytes);
            ReadsOrRefuses(bytes, SomeColumns[i % SomeColumns.Length]);
        }
    }

    [Fact]
    public void Random_text_made_of_the_characters_files_are_built_from_reads_or_is_refused()
    {
        const string alphabet = ",,,\"\"\n\r\r\n0123456789//--..$()+ <>/OFXSTMTRNDPOEACURDEFBKLISAME&;amplt AUD\t\u00e9\u0000";
        var random = new Random(1216);
        for (var i = 0; i < 3000; i++)
        {
            var text = new StringBuilder();
            var length = random.Next(0, 300);
            for (var j = 0; j < length; j++) text.Append(alphabet[random.Next(alphabet.Length)]);
            ReadsOrRefuses(Encoding.UTF8.GetBytes(text.ToString()), SomeColumns[i % SomeColumns.Length]);
        }
    }

    [Fact]
    public void Samples_with_random_bytes_changed_read_or_are_refused()
    {
        var random = new Random(31);
        foreach (var sample in Samples)
        {
            var original = Encoding.UTF8.GetBytes(sample);
            for (var i = 0; i < 300; i++)
            {
                var bytes = (byte[])original.Clone();
                for (var k = random.Next(1, 6); k > 0; k--) bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
                ReadsOrRefuses(bytes, SomeColumns[i % SomeColumns.Length]);
            }
        }
    }
}
