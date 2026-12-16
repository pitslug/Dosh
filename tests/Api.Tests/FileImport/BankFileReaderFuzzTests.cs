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

    /// <summary>The cells small files are built from: empty, a date, positive, negative and zero figures, a word, and a
    /// quoted word holding a comma.</summary>
    private static readonly string[] ShapeCells = { "", "05/12/2026", "5.00", "-3.00", "0.00", "word", "\"a, b\"" };

    [Fact]
    public void Every_small_CSV_shape_is_read_or_refused_and_any_columns_given_back_could_be_chosen()
    {
        var failures = new List<string>();
        var checkedFiles = 0;

        void Check(string file)
        {
            checkedFiles++;
            try
            {
                var read = BankFileReader.Read(Encoding.UTF8.GetBytes(file), null);
                if (read.Columns is { } columns && CsvRows.Problem(columns) is { } problem) failures.Add($"{problem} <- {file}");
            }
            catch (ApiProblem)
            {
            }
            catch (Exception e)
            {
                failures.Add($"{e.GetType().Name} <- {file}");
            }
        }

        IEnumerable<string> LinesOf(int columns)
        {
            var count = (int)Math.Pow(ShapeCells.Length, columns);
            for (var n = 0; n < count; n++)
            {
                var cells = new string[columns];
                var rest = n;
                for (var c = 0; c < columns; c++) { cells[c] = ShapeCells[rest % ShapeCells.Length]; rest /= ShapeCells.Length; }
                yield return string.Join(",", cells);
            }
        }

        void CheckLines(IReadOnlyList<string> lines, int columns)
        {
            var body = string.Join("\n", lines) + "\n";
            Check(body);
            Check(string.Join(",", new[] { "Date", "Amount", "Description", "Note" }.Take(columns)) + "\n" + body);
        }

        // Every shape of one line of 2 to 4 columns, two lines of 2 or 3 columns, and three lines of 2 columns.
        for (var columns = 2; columns <= 4; columns++)
        {
            foreach (var line in LinesOf(columns)) CheckLines(new[] { line }, columns);
        }
        for (var columns = 2; columns <= 3; columns++)
        {
            var all = LinesOf(columns).ToList();
            foreach (var a in all) foreach (var b in all) CheckLines(new[] { a, b }, columns);
        }
        var two = LinesOf(2).ToList();
        foreach (var a in two) foreach (var b in two) foreach (var c in two) CheckLines(new[] { a, b, c }, 2);

        // Larger shapes drawn at random: up to three lines of 4 columns, three lines of 3.
        var random = new Random(4031);
        var three = LinesOf(3).ToList();
        var four = LinesOf(4).ToList();
        for (var i = 0; i < 20_000; i++)
        {
            var pool = i % 2 == 0 ? three : four;
            var lines = Enumerable.Range(0, random.Next(2, 4)).Select(_ => pool[random.Next(pool.Count)]).ToList();
            CheckLines(lines, i % 2 == 0 ? 3 : 4);
        }

        Assert.True(checkedFiles > 500_000, $"only {checkedFiles} files");
        Assert.True(failures.Count == 0, $"{failures.Count} failed, for example:\n{string.Join("\n", failures.Take(5))}");
    }
}
