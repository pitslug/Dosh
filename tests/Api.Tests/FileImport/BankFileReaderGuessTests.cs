using Budgeting.Api.FileImport;
using static Budgeting.Api.Tests.FileImport.BankFileReaderKit;

namespace Budgeting.Api.Tests.FileImport;

/// <summary>Guessing an account's first columns from the file (docs/SPEC.md 4.31 "Columns").</summary>
public class BankFileReaderGuessTests
{
    [Fact]
    public void An_everyday_export_with_no_headings_guesses_date_amount_and_the_last_description()
    {
        var read = Read(Everyday);

        Assert.True(read.ColumnsGuessed);
        Assert.Null(read.ColumnsProblem);
        Assert.Equal(Columns(date: 0, amount: 1, description: 2), read.Columns);
        Assert.Equal(4, read.Rows.Count);
        Assert.Equal("CORNER GROCER 0421, EXAMPLEVILLE AU", read.Rows[0].PayeeText);
        Assert.Equal(1, read.ZeroSkipped);
    }

    [Fact]
    public void Dates_that_read_either_way_are_guessed_day_month_year()
    {
        var read = Read(Card);

        Assert.Equal(DateOrder.DayMonthYear, read.Columns!.DateOrder);
        Assert.Equal(new DateOnly(2026, 12, 10), read.Rows[0].Date);
    }

    [Fact]
    public void A_loan_export_is_guessed_like_an_everyday_one()
    {
        var read = Read(Loan);

        Assert.Equal(Columns(date: 0, amount: 1, description: 2), read.Columns);
        Assert.Equal(2, read.Rows.Count);
    }

    [Fact]
    public void A_second_part_above_twelve_proves_month_day_year()
    {
        var read = Read("12/01/2026,-3.00,Something\n12/15/2026,-4.00,Other\n");

        Assert.Equal(DateOrder.MonthDayYear, read.Columns!.DateOrder);
        Assert.Equal(new DateOnly(2026, 12, 15), read.Rows[1].Date);
    }

    [Fact]
    public void A_first_part_above_twelve_keeps_day_month_year()
    {
        Assert.Equal(DateOrder.DayMonthYear, Read("13/01/2026,-3.00,Something\n").Columns!.DateOrder);
    }

    [Fact]
    public void A_four_digit_first_part_is_year_month_day()
    {
        var read = Read("2026-12-01,Shop,-3.00\n2026-12-02,Other,-4.00\n");

        Assert.Equal(Columns(date: 0, amount: 2, description: 1, order: DateOrder.YearMonthDay), read.Columns);
    }

    [Fact]
    public void A_heading_row_is_found_when_its_date_and_amount_do_not_read_but_the_next_line_does()
    {
        var read = Read("Date,Amount,Description\n05/12/2026,-3.00,Shop\n");

        Assert.Equal(Columns(date: 0, amount: 1, description: 2, headings: true), read.Columns);
        Assert.Equal(2, Assert.Single(read.Rows).Line);
    }

    [Fact]
    public void Headings_name_the_Out_and_In_columns_and_a_balance_is_never_the_amount()
    {
        var read = Read(OutIn);

        Assert.Equal(Columns(date: 0, amount: null, description: 1, order: DateOrder.YearMonthDay, headings: true, @out: 2, @in: 3, width: 5),
            read.Columns);
        Assert.Equal(new[] { -450L, 123456L, -2000L }, read.Rows.Select(r => r.AmountCents));
    }

    [Fact]
    public void Headings_naming_credit_first_make_it_In()
    {
        var read = Read("Date,Details,Credit,Debit\n05/12/2026,Pay,100.00,\n06/12/2026,Shop,,3.00\n");

        Assert.Equal(2, read.Columns!.In);
        Assert.Equal(3, read.Columns.Out);
        Assert.Equal(new[] { 10000L, -300L }, read.Rows.Select(r => r.AmountCents));
    }

    [Fact]
    public void Two_amount_columns_never_both_filled_with_no_headings_take_the_earlier_as_Out()
    {
        var read = Read("05/12/2026,Shop,3.00,,97.00\n06/12/2026,Pay,,100.00,197.00\n");

        Assert.Equal(Columns(date: 0, amount: null, description: 1, @out: 2, @in: 3, width: 5), read.Columns);
        Assert.Equal(new[] { -300L, 10000L }, read.Rows.Select(r => r.AmountCents));
    }

    [Fact]
    public void The_description_is_the_text_column_with_the_longest_values()
    {
        var read = Read("05/12/2026,-3.00,EFTPOS,A much longer description of the purchase\n06/12/2026,-4.00,EFTPOS,Another long description here\n");

        Assert.Equal(3, read.Columns!.Description);
        Assert.Null(read.Columns.Note);
    }

    [Fact]
    public void A_file_whose_columns_cannot_be_guessed_answers_a_columns_problem_with_a_best_guess()
    {
        var read = Read("hello,world\nfoo,bar\n");

        Assert.True(read.ColumnsGuessed);
        Assert.Equal("The columns could not be worked out from this file. Choose which column is which.", read.ColumnsProblem);
        Assert.NotNull(read.Columns);
        Assert.Empty(read.Rows);
        Assert.Equal(2, read.FirstLines.Count);
    }

    [Fact]
    public void A_file_of_only_headings_has_no_transactions_when_guessing()
    {
        AssertRefusal(Refused("Date,Amount,Description\n"), BankFileCodes.NoRows, "This file has no transactions.");
    }

    [Fact]
    public void A_file_of_only_zero_amounts_has_no_transactions_when_guessing()
    {
        AssertRefusal(Refused("05/12/2026,0.00,A\n"), BankFileCodes.NoRows, "This file has no transactions.");
    }

    [Fact]
    public void A_balance_column_before_the_amount_is_never_the_amount()
    {
        var read = Read("Date,Balance,Amount,Description\n05/12/2026,100.00,-3.00,Shop\n06/12/2026,97.00,-4.00,Other\n");

        Assert.Equal(2, read.Columns!.Amount);
        Assert.Equal(new[] { -300L, -400L }, read.Rows.Select(r => r.AmountCents));
    }

    [Fact]
    public void Debit_and_credit_columns_filled_with_zero_are_Out_and_In_with_headings()
    {
        var read = Read("Date,Description,Debit,Credit\n05/12/2026,Shop,3.00,0.00\n06/12/2026,Pay,0.00,100.00\n");

        Assert.Equal(Columns(0, null, 1, headings: true, @out: 2, @in: 3, width: 4), read.Columns);
        Assert.Equal(new[] { -300L, 10000L }, read.Rows.Select(r => r.AmountCents));
    }

    [Fact]
    public void Two_columns_filled_with_zero_where_the_other_has_money_are_Out_and_In_without_headings()
    {
        var read = Read("05/12/2026,Shop,3.00,0.00\n06/12/2026,Pay,0.00,100.00\n");

        Assert.Equal(Columns(0, null, 1, @out: 2, @in: 3, width: 4), read.Columns);
    }

    [Fact]
    public void A_reference_number_column_is_not_the_amount_when_another_column_has_decimals()
    {
        var read = Read("05/12/2026,12345,-3.00,Shop\n06/12/2026,12346,-4.00,Other\n");

        Assert.Equal(2, read.Columns!.Amount);
    }

    [Theory]
    [InlineData("hello,world\nfoo,bar\n")]
    [InlineData("hello,world,again\nfoo,bar,baz\n")]
    [InlineData("05/12/2026,Shop,Other\n06/12/2026,Pay,More\n")]
    public void A_guess_that_fails_still_gives_columns_that_could_be_chosen(string file)
    {
        var read = Read(file);

        Assert.NotNull(read.ColumnsProblem);
        Assert.Null(CsvRows.Problem(read.Columns!));
    }

    [Fact]
    public void A_guess_that_reads_some_lines_but_not_all_names_the_line_that_does_not_read()
    {
        var read = Read("05/12/2026,-3.00,Shop\n06/12/2026,oops,Other\n");

        Assert.Equal("Line 2: \"oops\" is not an amount.", read.ColumnsProblem);
        Assert.Equal(Columns(0, 1, 2), read.Columns);
    }

    [Fact]
    public void A_file_of_two_lines_of_a_hundred_thousand_cells_is_answered_quickly()
    {
        var line = "05/12/2026," + string.Join(",", Enumerable.Repeat("1.00", 100_000));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        var read = Read(line + "\n" + line + "\n");

        stopwatch.Stop();
        Assert.True(stopwatch.ElapsedMilliseconds < 1000, $"took {stopwatch.ElapsedMilliseconds} ms");
        Assert.True(read.Columns!.Width <= 50);
    }

    [Theory]
    [InlineData("5.00,\n,3.00\n")]
    [InlineData("5.00,,hello\n,3.00,world\n")]
    public void A_partial_guess_with_no_column_left_for_the_description_still_gives_columns_that_could_be_chosen(string file)
    {
        var read = Read(file);

        Assert.NotNull(read.ColumnsProblem);
        Assert.Null(CsvRows.Problem(read.Columns!));
    }
}
