using System.Security.Cryptography;
using System.Text;
using Budgeting.Api.Accounts;
using Budgeting.Api.BankFeed;
using Microsoft.AspNetCore.WebUtilities;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>From an openfeed transaction to an ingest row (docs/SPEC.md 4.18 "Pulling", steps 3 and 4). All values are synthetic.</summary>
public class FeedRowsTests
{
    private static readonly DateOnly Start = new(2026, 11, 1);
    // Brisbane keeps UTC+10 all year; where the system has no IANA zone data (Windows in invariant mode) the same offset stands in.
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.TryFindSystemTimeZoneById("Australia/Brisbane", out var zone)
        ? zone
        : TimeZoneInfo.CreateCustomTimeZone("Australia/Brisbane", TimeSpan.FromHours(10), "Australia/Brisbane", "Australia/Brisbane");

    private static OpenfeedTransaction Tx(string id = "tx-1", string? amount = "-12.34", string? currency = "AUD", string? status = "POSTED",
        string? posted = "2026-11-02T03:04:05Z", string? execution = null, string? value = null, string? transactionDate = null,
        string? description = "INVENTED SHOP 0001", string? reference = "REF-0001", string? merchant = "Invented Shop") =>
        new(id, "acct-1", amount, currency, status, posted, execution, value, transactionDate, description, reference, merchant);

    private static FeedRow Kept(OpenfeedTransaction t, string bankAccountId = "acct-1")
    {
        var (row, skip) = FeedRows.Map(t, bankAccountId, Start, Brisbane);
        Assert.Null(skip);
        return Assert.IsType<FeedRow>(row);
    }

    private static FeedSkip Skipped(OpenfeedTransaction t)
    {
        var (row, skip) = FeedRows.Map(t, "acct-1", Start, Brisbane);
        Assert.Null(row);
        return Assert.IsType<FeedSkip>(skip);
    }

    [Theory]
    [InlineData("PENDING")]
    [InlineData(null)]
    [InlineData("posted-ish")]
    public void Only_posted_rows_are_kept(string? status) => Assert.Equal(FeedSkip.Pending, Skipped(Tx(status: status)));

    [Fact]
    public void A_posted_row_is_kept_with_its_amount_in_cents() => Assert.Equal(-1234, Kept(Tx()).AmountCents);

    [Fact]
    public void Control_characters_in_the_payee_and_memo_are_read_as_white_space_so_no_nul_is_ever_stored()
    {
        var nul = (char)0;
        var fromMerchant = Kept(Tx(merchant: nul + "Invented" + nul + nul + "Shop" + (char)1, description: "SHOP" + (char)27 + "[31m" + (char)127 + "0001"));
        var fromDescription = Kept(Tx(merchant: nul + " " + (char)9, description: "Invented" + (char)11 + "Cafe", reference: "REF" + nul));

        Assert.Equal(("Invented Shop", "SHOP [31m 0001"), (fromMerchant.PayeeName, fromMerchant.Memo));
        Assert.Equal(("Invented Cafe", "REF"), (fromDescription.PayeeName, fromDescription.Memo));
        foreach (var text in new[] { fromMerchant.PayeeName, fromMerchant.Memo!, fromDescription.PayeeName, fromDescription.Memo! })
            Assert.DoesNotContain(text, char.IsControl);
    }

    [Fact]
    public void A_row_dated_before_the_start_date_is_skipped_and_one_on_it_is_kept()
    {
        Assert.Equal(FeedSkip.BeforeStart, Skipped(Tx(posted: "2026-10-31T01:00:00Z")));
        Assert.Equal(Start, Kept(Tx(posted: "2026-11-01T01:00:00Z")).Date);
    }

    [Fact]
    public void The_posted_time_is_read_in_the_servers_time_zone() =>
        Assert.Equal(new DateOnly(2026, 12, 7), Kept(Tx(posted: "2026-12-06T15:30:00Z")).Date);

    [Theory]
    [InlineData("2026-12-07T00:00:00+11:00", "2026-12-07")] // midnight in Sydney is 11 pm the day before in Brisbane: the bank's date stands
    [InlineData("2026-12-06T22:00:00-02:00", "2026-12-06")]
    [InlineData("2026-12-06T23:59:59+10:00", "2026-12-06")]
    [InlineData("2026-12-06T15:30:00Z", "2026-12-07")]
    [InlineData("2026-12-06T15:30:00.250Z", "2026-12-07")]
    [InlineData("2026-12-06T15:30:00", "2026-12-07")]
    [InlineData("2026-12-06T15:30:00+00:00", "2026-12-07")] // an explicit zero offset is UTC, as Z is
    [InlineData("2026-12-06T15:30:00-00:00", "2026-12-07")]
    public void A_time_with_an_offset_keeps_its_own_date_and_one_in_utc_or_with_none_takes_the_servers(string posted, string date) =>
        Assert.Equal(DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), Kept(Tx(posted: posted)).Date);

    [Theory]
    [InlineData("")]
    [InlineData("PENDING")]
    public void A_row_with_no_transaction_id_is_skipped_as_no_id(string status) =>
        Assert.Equal(FeedSkip.NoId, Skipped(Tx(id: "", status: status)));

    [Fact]
    public void Each_date_falls_back_in_order()
    {
        Assert.Equal(new DateOnly(2026, 11, 5), Kept(Tx(posted: "2026-11-05T01:00:00Z", execution: "2026-11-06T01:00:00Z", value: "2026-11-07", transactionDate: "2026-11-08")).Date);
        Assert.Equal(new DateOnly(2026, 11, 6), Kept(Tx(posted: null, execution: "2026-11-06T01:00:00Z", value: "2026-11-07", transactionDate: "2026-11-08")).Date);
        Assert.Equal(new DateOnly(2026, 11, 7), Kept(Tx(posted: null, execution: null, value: "2026-11-07", transactionDate: "2026-11-08")).Date);
        Assert.Equal(new DateOnly(2026, 11, 8), Kept(Tx(posted: null, execution: null, value: null, transactionDate: "2026-11-08")).Date);
        // The execution time is read in the server's zone too.
        Assert.Equal(new DateOnly(2026, 11, 7), Kept(Tx(posted: null, execution: "2026-11-06T20:00:00Z")).Date);
    }

    [Fact]
    public void A_row_with_no_date_or_one_outside_the_bounds_is_skipped_as_no_date()
    {
        Assert.Equal(FeedSkip.NoDate, Skipped(Tx(posted: null)));
        Assert.Equal(FeedSkip.NoDate, Skipped(Tx(posted: "not a date")));
        Assert.Equal(FeedSkip.NoDate, Skipped(Tx(posted: "3000-01-02T00:00:00Z")));
        Assert.Equal(FeedSkip.NoDate, Skipped(Tx(posted: null, transactionDate: "3001-01-01")));
    }

    [Theory]
    [InlineData("1.234")]
    [InlineData(null)]
    [InlineData("12,00")]
    [InlineData("10000000000.01")]
    public void An_unreadable_or_unbounded_amount_is_skipped(string? amount) => Assert.Equal(FeedSkip.BadAmount, Skipped(Tx(amount: amount)));

    [Fact]
    public void Australian_dollars_and_a_missing_currency_are_kept_and_any_other_currency_is_skipped()
    {
        Kept(Tx(currency: "AUD"));
        Kept(Tx(currency: null));
        Assert.Equal(FeedSkip.NotAud, Skipped(Tx(currency: "NZD")));
    }

    [Fact]
    public void The_merchant_name_is_the_payee_and_the_description_the_memo()
    {
        var row = Kept(Tx(merchant: "  Invented Shop  ", description: " INVENTED SHOP 0001 ", reference: "REF-0001"));
        Assert.Equal(("Invented Shop", "INVENTED SHOP 0001"), (row.PayeeName, row.Memo));
    }

    [Fact]
    public void Runs_of_spaces_tabs_and_line_breaks_in_the_payee_and_memo_become_one_space()
    {
        var gap = new string(' ', 33);
        var fromMerchant = Kept(Tx(merchant: "Invented" + gap + "Shop", description: "PAYMENT" + gap + "TO INVENTED PLACE\t\tX0P0"));
        Assert.Equal(("Invented Shop", "PAYMENT TO INVENTED PLACE X0P0"), (fromMerchant.PayeeName, fromMerchant.Memo));
        var fromDescription = Kept(Tx(merchant: null, description: "INVENTED" + gap + "SHOP", reference: "REF\r\n   0001"));
        Assert.Equal(("INVENTED SHOP", "REF 0001"), (fromDescription.PayeeName, fromDescription.Memo));
    }

    [Fact]
    public void A_memo_that_fits_once_its_gaps_are_closed_is_kept_whole()
    {
        var words = string.Join(new string(' ', 40), Enumerable.Repeat("word", FieldLimits.Memo / 10));
        Assert.True(words.Length > FieldLimits.Memo);
        Assert.Equal(string.Join(' ', Enumerable.Repeat("word", FieldLimits.Memo / 10)), Kept(Tx(description: words)).Memo);
    }

    [Fact]
    public void A_payee_that_fits_once_its_gaps_are_closed_is_kept_whole()
    {
        var name = string.Join(new string(' ', 40), Enumerable.Repeat("shop", FieldLimits.Name / 10));
        Assert.True(name.Length > FieldLimits.Name);
        Assert.Equal(string.Join(' ', Enumerable.Repeat("shop", FieldLimits.Name / 10)), Kept(Tx(merchant: name)).PayeeName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void A_blank_merchant_falls_back_to_the_description_and_the_reference_becomes_the_memo(string? merchant)
    {
        var row = Kept(Tx(merchant: merchant, description: " INVENTED SHOP 0001 ", reference: "REF-0001"));
        Assert.Equal(("INVENTED SHOP 0001", "REF-0001"), (row.PayeeName, row.Memo));
    }

    [Fact]
    public void The_import_id_is_the_bank_feed_prefix_and_a_hash_of_the_bank_account_and_the_transaction()
    {
        var expected = "bank-feed:" + WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes("acct-1\ntx-1")));
        Assert.Equal(expected, Kept(Tx(id: "tx-1")).ImportId);
        Assert.Equal(expected, Kept(Tx(id: "tx-1")).ImportId);
        Assert.NotEqual(expected, Kept(Tx(id: "tx-1"), bankAccountId: "acct-2").ImportId);
        Assert.NotEqual(expected, Kept(Tx(id: "tx-2")).ImportId);
        Assert.DoesNotContain("acct-1", expected);
    }

    [Fact]
    public void Long_text_is_cut_to_its_limit()
    {
        var row = Kept(Tx(merchant: new string('m', FieldLimits.Name + 50), description: new string('d', FieldLimits.Memo + 50)));
        Assert.Equal(new string('m', FieldLimits.Name), row.PayeeName);
        Assert.Equal(new string('d', FieldLimits.Memo), row.Memo);
    }
}
