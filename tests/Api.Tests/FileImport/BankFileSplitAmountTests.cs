using Budgeting.Api.FileImport;
using static Budgeting.Api.Tests.FileImport.BankFileReaderKit;

namespace Budgeting.Api.Tests.FileImport;

/// <summary>
/// An unquoted amount with a comma in it ("1,234.56") in a file whose description is last splits the amount in two: the rest
/// went into the description and the amount read as 1.00 (security review of 21 December 2026). Such a line does not read;
/// the preview says why in plain words. A description with commas in it still reads. Invented figures.
/// </summary>
public class BankFileSplitAmountTests
{
    private static readonly CsvColumns ThreeColumns = Columns(date: 0, amount: 1, description: 2);

    [Fact]
    public void An_unquoted_amount_with_a_comma_does_not_read_and_the_preview_says_why()
    {
        var read = Read("15/12/2026,-12.50,CORNER GROCER\n1/12/2026,-1,234.56,RENT EXAMPLE REALTY\n", ThreeColumns);

        Assert.Empty(read.Rows);
        Assert.Equal("Line 2: \"-1,234.56\" looks like an amount with a comma in it, which splits it in two. Export the file with amounts in quotes, or without commas in them.",
            read.ColumnsProblem);
    }

    [Fact]
    public void An_unquoted_amount_with_a_comma_in_an_out_column_does_not_read()
    {
        var read = Read("15/12/2026,12.50,,CORNER GROCER\n1/12/2026,1,234.56,,RENT EXAMPLE REALTY\n",
            Columns(date: 0, amount: null, @out: 1, @in: 2, description: 3, width: 4));

        Assert.Empty(read.Rows);
        Assert.StartsWith("Line 2: \"1,234.56\" looks like an amount with a comma in it", read.ColumnsProblem);
    }

    [Fact]
    public void A_description_with_commas_after_a_plain_amount_still_reads()
    {
        var read = Read("15/12/2026,-12,SMITH, J AND CO, 100 EXAMPLE ST\n1/12/2026,-5,123 MAIN ST, EXAMPLEVILLE\n", ThreeColumns);

        Assert.Null(read.ColumnsProblem);
        Assert.Equal(new[] { -1200L, -500L }, read.Rows.Select(r => r.AmountCents));
        Assert.Equal("123 MAIN ST, EXAMPLEVILLE", read.Rows[1].PayeeText);
    }

    [Fact]
    public void A_quoted_amount_with_a_comma_reads()
    {
        var read = Read("1/12/2026,\"-1,234.56\",RENT EXAMPLE REALTY\n", ThreeColumns);

        Assert.Null(read.ColumnsProblem);
        Assert.Equal(-123456, Assert.Single(read.Rows).AmountCents);
    }
}
