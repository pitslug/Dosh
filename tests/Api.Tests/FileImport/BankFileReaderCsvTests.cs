using Budgeting.Api.FileImport;
using static Budgeting.Api.Tests.FileImport.BankFileReaderKit;

namespace Budgeting.Api.Tests.FileImport;

/// <summary>Reading CSV exports under given columns (docs/SPEC.md 4.31 "Reading a file" and "Columns").</summary>
public class BankFileReaderCsvTests
{
    private static readonly CsvColumns ThreeColumns = Columns(date: 0, amount: 1, description: 2);

    [Fact]
    public void An_everyday_export_reads_with_the_unquoted_last_description_taking_the_rest_of_the_line()
    {
        var read = Read(Everyday, ThreeColumns);

        Assert.Equal(BankFileFormat.Csv, read.Format);
        Assert.Null(read.ColumnsProblem);
        Assert.False(read.ColumnsGuessed);
        Assert.Equal(ThreeColumns, read.Columns);
        Assert.Equal(new[]
        {
            new BankFileRow(1, new DateOnly(2026, 12, 15), -1250, "CORNER GROCER 0421, EXAMPLEVILLE AU", null),
            new BankFileRow(2, new DateOnly(2026, 12, 14), 150000, "SALARY MADEUP PTY LTD", null),
            new BankFileRow(3, new DateOnly(2026, 12, 13), -420, "TRANSFER TO SAVINGS, REF 99, THANK YOU", null),
            new BankFileRow(5, new DateOnly(2026, 12, 1), -123456, "RENT EXAMPLE REALTY", null),
        }, read.Rows);
    }

    [Fact]
    public void A_zero_amount_is_skipped_and_counted()
    {
        var read = Read(Everyday, ThreeColumns);

        Assert.Equal(1, read.ZeroSkipped);
        Assert.DoesNotContain(read.Rows, r => r.AmountCents == 0);
    }

    [Fact]
    public void The_first_five_non_blank_lines_come_back_split_into_cells_as_they_are_in_the_file_and_cleaned()
    {
        var read = Read("\n" + Everyday, ThreeColumns);

        Assert.Equal(5, read.FirstLines.Count);
        Assert.Equal(new[] { "15/12/2026", "-12.50", "CORNER GROCER 0421", "EXAMPLEVILLE AU" }, read.FirstLines[0]);
        Assert.Equal(new[] { "1/12/2026", "-1,234.56", "RENT EXAMPLE REALTY" }, read.FirstLines[4]);
    }

    [Fact]
    public void A_card_export_keeps_its_foreign_currency_text_in_the_description()
    {
        var read = Read(Card, ThreeColumns);

        Assert.Equal(3, read.Rows.Count);
        Assert.Equal("ONLINE STORE EXAMPLE SAN FRANCISCO US ## 16.00 USD @ 0.6322", read.Rows[0].PayeeText);
        Assert.Equal(-2531, read.Rows[0].AmountCents);
        Assert.Equal("PAYMENT RECEIVED, THANK YOU", read.Rows[1].PayeeText);
        Assert.Equal(20000, read.Rows[1].AmountCents);
        Assert.Equal(-95, read.Rows[2].AmountCents);
    }

    [Fact]
    public void A_loan_export_reads_interest_below_zero_and_a_repayment_above()
    {
        var read = Read(Loan, ThreeColumns);

        Assert.Equal(new[] { -81244L, 100000L }, read.Rows.Select(r => r.AmountCents));
        Assert.Equal(new DateOnly(2026, 11, 28), read.Rows[1].Date);
    }

    [Fact]
    public void Out_and_In_columns_give_money_out_below_zero_and_money_in_above_after_a_heading_row()
    {
        var columns = Columns(date: 0, amount: null, description: 1, order: DateOrder.YearMonthDay, headings: true, @out: 2, @in: 3, width: 5);

        var read = Read(OutIn, columns);

        Assert.Equal(new[]
        {
            new BankFileRow(2, new DateOnly(2026, 12, 1), -450, "Coffee Place", null),
            new BankFileRow(3, new DateOnly(2026, 12, 2), 123456, "Pay Day Example", null),
            new BankFileRow(4, new DateOnly(2026, 12, 3), -2000, "Bookshop Example", null),
        }, read.Rows);
    }

    [Fact]
    public void Only_an_Out_column_reads_every_figure_as_money_out()
    {
        var read = Read("05/12/2026,Shop,4.50\n", Columns(date: 0, amount: null, description: 1, @out: 2));

        Assert.Equal(-450, Assert.Single(read.Rows).AmountCents);
    }

    [Fact]
    public void Month_day_year_dates_read_under_that_order()
    {
        var read = Read("12/15/2026,-3.00,Something\n1/2/2026,-4.00,Other\n", Columns(0, 1, 2, DateOrder.MonthDayYear));

        Assert.Equal(new[] { new DateOnly(2026, 12, 15), new DateOnly(2026, 1, 2) }, read.Rows.Select(r => r.Date));
    }

    [Fact]
    public void Year_month_day_dates_read_with_dashes_slashes_or_dots()
    {
        var read = Read("2026-12-15,-3.00,A\n2026/1/2,-4.00,B\n2026.03.04,-5.00,C\n", Columns(0, 1, 2, DateOrder.YearMonthDay));

        Assert.Equal(new[] { new DateOnly(2026, 12, 15), new DateOnly(2026, 1, 2), new DateOnly(2026, 3, 4) }, read.Rows.Select(r => r.Date));
    }

    [Fact]
    public void Brackets_a_dollar_sign_and_thousands_commas_read_as_amounts()
    {
        var read = Read("05/12/2026,($45.00),Reversal\n06/12/2026,\"$1,234.56\",Deposit\n07/12/2026,-$3.10,Fee\n08/12/2026,+7,Whole dollars\n09/12/2026,0.5,Half\n",
            ThreeColumns);

        Assert.Equal(new[] { -4500L, 123456L, -310L, 700L, 50L }, read.Rows.Select(r => r.AmountCents));
    }

    [Fact]
    public void Reverse_amounts_turns_money_out_shown_as_positive_into_money_out()
    {
        var read = Read("05/12/2026,45.00,Shop\n06/12/2026,-100.00,Refund\n", Columns(0, 1, 2, reverse: true));

        Assert.Equal(new[] { -4500L, 10000L }, read.Rows.Select(r => r.AmountCents));
    }

    [Fact]
    public void A_note_column_becomes_the_memo_and_an_empty_one_none()
    {
        var read = Read("05/12/2026,-1.00,Shop,Ref 77\n06/12/2026,-2.00,Other,\n", Columns(0, 1, 2, note: 3, width: 4));

        Assert.Equal("Ref 77", read.Rows[0].Memo);
        Assert.Null(read.Rows[1].Memo);
    }

    [Fact]
    public void A_quoted_description_keeps_its_commas_and_a_doubled_quote_is_one_quote()
    {
        var read = Read("05/12/2026,-3.00,\"Say \"\"hi\"\", friend\"\n", ThreeColumns);

        Assert.Equal("Say \"hi\", friend", Assert.Single(read.Rows).PayeeText);
    }

    [Fact]
    public void Text_is_cleaned_as_bank_feed_text_is_and_cut_to_the_field_limits()
    {
        var read = Read($"05/12/2026,-3.00,\"  A\tB   C  \",x\n06/12/2026,-3.00,{new string('D', 300)},{new string('M', 1100)}\n",
            Columns(0, 1, 2, note: 3, width: 4));

        Assert.Equal("A B C", read.Rows[0].PayeeText);
        Assert.Equal(200, read.Rows[1].PayeeText.Length);
        Assert.Equal(1000, read.Rows[1].Memo!.Length);
    }

    [Fact]
    public void An_empty_description_is_an_empty_payee()
    {
        var read = Read("05/12/2026,-3.00,\n", ThreeColumns);

        Assert.Equal("", Assert.Single(read.Rows).PayeeText);
    }

    [Fact]
    public void A_date_that_does_not_read_under_the_order_is_a_columns_problem_naming_its_line()
    {
        var read = Read("14/12/2026,-1.00,A\n13/12/2026,-2.00,B\n15/13/2026,-3.00,C\n", ThreeColumns);

        Assert.Equal("Line 3: \"15/13/2026\" is not a date in day/month/year.", read.ColumnsProblem);
        Assert.Empty(read.Rows);
        Assert.Equal(0, read.ZeroSkipped);
        Assert.Equal(ThreeColumns, read.Columns);
        Assert.False(read.ColumnsGuessed);
        Assert.Equal(3, read.FirstLines.Count);
    }

    [Theory]
    [InlineData("12/15/2026,-3.00,A\n", DateOrder.DayMonthYear, "Line 1: \"12/15/2026\" is not a date in day/month/year.")]
    [InlineData("2026-12-15,-3.00,A\n", DateOrder.DayMonthYear, "Line 1: \"2026-12-15\" is not a date in day/month/year.")]
    [InlineData("15/12/2026,-3.00,A\n", DateOrder.YearMonthDay, "Line 1: \"15/12/2026\" is not a date in year-month-day.")]
    [InlineData("15/12/2026,-3.00,A\n", DateOrder.MonthDayYear, "Line 1: \"15/12/2026\" is not a date in month/day/year.")]
    [InlineData("30/02/2026,-3.00,A\n", DateOrder.DayMonthYear, "Line 1: \"30/02/2026\" is not a date in day/month/year.")]
    [InlineData("01/01/1899,-3.00,A\n", DateOrder.DayMonthYear, "Line 1: \"01/01/1899\" is before 1900 or after 2999.")]
    [InlineData("01/01/3000,-3.00,A\n", DateOrder.DayMonthYear, "Line 1: \"01/01/3000\" is before 1900 or after 2999.")]
    [InlineData("01/01/0000,-3.00,A\n", DateOrder.DayMonthYear, "Line 1: \"01/01/0000\" is before 1900 or after 2999.")]
    [InlineData(",-3.00,A\n", DateOrder.DayMonthYear, "Line 1 has no date.")]
    public void Dates_that_do_not_read_say_why(string file, DateOrder order, string words)
    {
        Assert.Equal(words, Read(file, Columns(0, 1, 2, order)).ColumnsProblem);
    }

    [Theory]
    [InlineData("05/12/2026,abc,A\n", "Line 1: \"abc\" is not an amount.")]
    [InlineData("05/12/2026,1.234,A\n", "Line 1: \"1.234\" is not an amount.")]
    [InlineData("05/12/2026,\"1,23.00\",A\n", "Line 1: \"1,23.00\" is not an amount.")]
    [InlineData("05/12/2026,(-4.00),A\n", "Line 1: \"(-4.00)\" is not an amount.")]
    [InlineData("05/12/2026,,A\n", "Line 1 has no amount.")]
    [InlineData("05/12/2026,10000000000.01,A\n", "Line 1: \"10000000000.01\" is beyond the largest amount the app can hold.")]
    [InlineData("05/12/2026,-99999999999999999999999,A\n", "Line 1: \"-99999999999999999999999\" is beyond the largest amount the app can hold.")]
    public void Amounts_that_do_not_read_say_why(string file, string words)
    {
        Assert.Equal(words, Read(file, ThreeColumns).ColumnsProblem);
    }

    [Fact]
    public void The_largest_amount_the_app_holds_reads()
    {
        Assert.Equal(-1_000_000_000_000, Assert.Single(Read("05/12/2026,-10000000000.00,A\n", ThreeColumns).Rows).AmountCents);
    }

    [Theory]
    [InlineData("05/12/2026,A,1.00,2.00\n", "Line 1 has an amount in both Out and In.")]
    [InlineData("05/12/2026,A,,\n", "Line 1 has no amount in Out or In.")]
    [InlineData("05/12/2026,A,x,\n", "Line 1: \"x\" is not an amount.")]
    public void Out_and_In_that_do_not_read_say_why(string file, string words)
    {
        Assert.Equal(words, Read(file, Columns(0, null, 1, @out: 2, @in: 3, width: 4)).ColumnsProblem);
    }

    [Fact]
    public void A_line_without_a_chosen_column_says_how_many_it_has()
    {
        var read = Read("05/12/2026,-1.00,A,B\n06/12/2026,-2.00\n", Columns(0, 1, 2, note: 3, width: 4));

        Assert.Equal("Line 2 has only 2 columns.", read.ColumnsProblem);
    }

    [Theory]
    [InlineData(0, null, null, null, 2, null, "Choose which column is the Amount, or which are Out and In.")]
    [InlineData(0, 1, 3, null, 2, null, "Choose which column is the Amount, or which are Out and In.")]
    [InlineData(0, 0, null, null, 2, null, "Each column can be chosen for one thing only.")]
    [InlineData(0, 1, null, null, 2, 1, "Each column can be chosen for one thing only.")]
    [InlineData(0, null, 1, 1, 2, null, "Each column can be chosen for one thing only.")]
    [InlineData(-1, 1, null, null, 2, null, "Each chosen column must be one of the file's columns.")]
    public void Columns_that_cannot_be_used_are_a_columns_problem(int date, int? amount, int? @out, int? @in, int description, int? note, string words)
    {
        var columns = new CsvColumns(false, date, amount, @out, @in, description, note, DateOrder.DayMonthYear, false, 4);

        var read = Read(Everyday, columns);

        Assert.Equal(words, read.ColumnsProblem);
        Assert.Equal(columns, read.Columns);
        Assert.Empty(read.Rows);
    }

    [Fact]
    public void Windows_1252_bytes_that_are_not_UTF_8_read_as_Windows_1252()
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes("05/12/2026,-3.00,CAF? R?S EXAMPLE\n");
        bytes[20] = 0xC9; // E acute
        bytes[23] = 0x92; // right single quote

        var read = BankFileReader.Read(bytes, ThreeColumns);

        Assert.Equal("CAF\u00c9 R\u2019S EXAMPLE", Assert.Single(read.Rows).PayeeText);
    }

    [Fact]
    public void UTF_8_text_reads_as_UTF_8()
    {
        Assert.Equal("CAF\u00c9 \u00e9t\u00e9", Assert.Single(Read("05/12/2026,-3.00,CAF\u00c9 \u00e9t\u00e9\n", ThreeColumns).Rows).PayeeText);
    }

    [Fact]
    public void A_byte_order_mark_is_not_part_of_the_first_date()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(System.Text.Encoding.UTF8.GetBytes("05/12/2026,-3.00,Shop\n")).ToArray();

        Assert.Equal(new DateOnly(2026, 12, 5), Assert.Single(BankFileReader.Read(bytes, ThreeColumns).Rows).Date);
    }

    [Fact]
    public void CR_only_and_CRLF_line_ends_read_with_their_line_numbers()
    {
        var cr = Read("05/12/2026,-3.00,A\r\r06/12/2026,-4.00,B\r", ThreeColumns);
        var crlf = Read("05/12/2026,-3.00,A\r\n06/12/2026,-4.00,B\r\n", ThreeColumns);

        Assert.Equal(new[] { 1, 3 }, cr.Rows.Select(r => r.Line));
        Assert.Equal(new[] { "A", "B" }, cr.Rows.Select(r => r.PayeeText));
        Assert.Equal(new[] { 1, 2 }, crlf.Rows.Select(r => r.Line));
    }

    [Fact]
    public void An_empty_file_has_no_transactions()
    {
        AssertRefusal(Refused("", ThreeColumns), BankFileCodes.NoRows, "This file has no transactions.");
        AssertRefusal(Refused("\n \r\n\n"), BankFileCodes.NoRows, "This file has no transactions.");
    }

    [Fact]
    public void A_file_of_only_zero_amounts_has_no_transactions()
    {
        AssertRefusal(Refused("05/12/2026,0.00,A\n06/12/2026,-0.00,B\n", ThreeColumns), BankFileCodes.NoRows, "This file has no transactions.");
    }

    [Fact]
    public void A_file_of_only_headings_has_no_transactions()
    {
        AssertRefusal(Refused("Date,Amount,Description\n", Columns(0, 1, 2, headings: true)), BankFileCodes.NoRows,
            "This file has no transactions.");
    }

    [Fact]
    public void A_file_with_one_column_is_not_a_CSV()
    {
        AssertRefusal(Refused("just some text\nmore text\n"), BankFileCodes.Unreadable,
            "This file could not be read: its first line has only one column. Choose a CSV or OFX file exported from your bank.");
    }

    [Fact]
    public void A_file_holding_nul_bytes_is_not_a_CSV()
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes("PK\0\0,1,2\n");

        AssertRefusal(Refused(bytes), BankFileCodes.Unreadable,
            "This file could not be read. Choose a CSV or OFX file exported from your bank.");
    }

    [Fact]
    public void More_than_twenty_thousand_rows_are_too_many()
    {
        var many = string.Concat(Enumerable.Repeat("05/12/2026,-1.00,A\n", BankFileReader.MaxRows + 1));

        AssertRefusal(Refused(many, ThreeColumns), BankFileCodes.TooLarge,
            "This file has more than 20,000 transactions. Export fewer days at a time.");
        AssertRefusal(Refused(many), BankFileCodes.TooLarge,
            "This file has more than 20,000 transactions. Export fewer days at a time.");
    }

    [Fact]
    public void Twenty_thousand_rows_and_a_heading_read()
    {
        var file = "Date,Amount,Description\n" + string.Concat(Enumerable.Repeat("05/12/2026,-1.00,A\n", BankFileReader.MaxRows));

        Assert.Equal(BankFileReader.MaxRows, Read(file, Columns(0, 1, 2, headings: true)).Rows.Count);
    }

    [Fact]
    public void Reverse_amounts_does_not_change_Out_and_In_columns()
    {
        var read = Read("05/12/2026,Shop,4.50,\n06/12/2026,Pay,,100.00\n",
            Columns(0, null, 1, @out: 2, @in: 3, reverse: true, width: 4));

        Assert.Equal(new[] { -450L, 10000L }, read.Rows.Select(r => r.AmountCents));
    }

    [Fact]
    public void Under_saved_columns_a_one_line_file_keeps_the_whole_unquoted_payee()
    {
        Assert.Equal("SMITH, JOHN", Assert.Single(Read("05/12/2026,-3.00,SMITH, JOHN\n", ThreeColumns).Rows).PayeeText);
    }

    [Fact]
    public void Under_saved_columns_a_file_where_every_payee_has_a_comma_keeps_the_whole_payees()
    {
        var read = Read("05/12/2026,-3.00,SMITH, JOHN\n06/12/2026,-4.00,DOE, JANE, JUNIOR\n", ThreeColumns);

        Assert.Equal(new[] { "SMITH, JOHN", "DOE, JANE, JUNIOR" }, read.Rows.Select(r => r.PayeeText));
    }

    [Fact]
    public void A_quoted_last_description_is_the_quoted_field_even_with_more_cells_after_it()
    {
        Assert.Equal("Coffee, Shop", Assert.Single(Read("05/12/2026,-3.00,\"Coffee, Shop\",\n", ThreeColumns).Rows).PayeeText);
    }

    [Fact]
    public void A_line_with_fewer_cells_than_the_saved_width_does_not_read()
    {
        Assert.Equal("Line 2 has only 3 columns.", Read("05/12/2026,-3.00,A,x\n06/12/2026,-3.00,B\n", Columns(0, 1, 2, width: 4)).ColumnsProblem);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(51)]
    [InlineData(0)]
    [InlineData(int.MaxValue)]
    public void A_width_outside_two_to_fifty_columns_is_a_columns_problem(int width)
    {
        Assert.Equal("A file can be read with 2 to 50 columns.", Read(Everyday, Columns(0, 1, 2, width: width)).ColumnsProblem);
    }

    [Theory]
    [InlineData("date")]
    [InlineData("amount")]
    [InlineData("out")]
    [InlineData("in")]
    [InlineData("description")]
    [InlineData("note")]
    [InlineData("at width")]
    public void A_column_index_outside_the_width_is_a_columns_problem(string which)
    {
        var columns = which switch
        {
            "date" => Columns(int.MaxValue, 1, 2),
            "amount" => Columns(0, int.MaxValue, 2),
            "out" => Columns(0, null, 2, @out: int.MaxValue, @in: 1),
            "in" => Columns(0, null, 2, @out: 1, @in: int.MaxValue),
            "description" => Columns(0, 1, int.MaxValue),
            "note" => Columns(0, 1, 2, note: int.MaxValue),
            _ => Columns(0, 1, 3),
        };

        var read = Read(Everyday, columns);

        Assert.Equal("Each chosen column must be one of the file's columns.", read.ColumnsProblem);
        Assert.Empty(read.Rows);
    }

    [Theory]
    [InlineData("-5.0000", -500)]
    [InlineData("12.500", 1250)]
    [InlineData("3.", 0)]
    public void Decimals_beyond_two_read_only_when_they_are_all_zero(string amount, long cents)
    {
        var read = Read($"05/12/2026,{amount},A\n06/12/2026,-1.00,B\n", ThreeColumns);

        if (cents == 0) Assert.Equal($"Line 1: \"{amount}\" is not an amount.", read.ColumnsProblem);
        else Assert.Equal(cents, read.Rows[0].AmountCents);
    }

    [Fact]
    public void Decimals_beyond_two_that_are_not_zero_do_not_read()
    {
        Assert.Equal("Line 1: \"-5.0010\" is not an amount.", Read("05/12/2026,-5.0010,A\n", ThreeColumns).ColumnsProblem);
    }

    [Fact]
    public void A_line_with_more_cells_than_the_width_when_the_description_is_not_last_does_not_read()
    {
        var read = Read("05/12/2026,Shop,-3.00\n06/12/2026,Smith, J,-4.00\n", Columns(0, 2, 1));

        Assert.Equal("Line 2 has 4 columns, more than the 3 chosen.", read.ColumnsProblem);
    }

    [Fact]
    public void A_quote_after_a_space_is_text_so_an_unquoted_last_description_takes_the_rest_of_the_line()
    {
        Assert.Equal("\"Smith, J\"", Assert.Single(Read("01/02/2026, -3.00, \"Smith, J\"\n", ThreeColumns).Rows).PayeeText);
    }
}
