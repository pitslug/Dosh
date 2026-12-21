namespace Budgeting.Tray.Rules.Tests;

public class ResetRequestTests
{
    [Fact]
    public void Filled_boxes_with_matching_passwords_are_accepted()
    {
        Assert.Null(ResetRequest.Refusal("alex", "a long new password", "a long new password"));
    }

    [Theory]
    [InlineData("", "a long new password", "a long new password")]
    [InlineData("alex", "", "")]
    [InlineData("alex", "a long new password", "")]
    [InlineData("alex", "", "a long new password")]
    public void An_empty_box_is_refused(string user, string password, string again)
    {
        Assert.Equal(TrayWords.ResetEmpty, ResetRequest.Refusal(user, password, again));
    }

    [Theory]
    [InlineData("al\nex", "a long new password", "a long new password")]
    [InlineData("alex", "a long\nnew password", "a long\nnew password")]
    [InlineData("alex", "a long\rnew password", "a long\rnew password")]
    [InlineData("alex", "a long new password", "a long new\npassword")]
    public void A_line_break_in_any_box_is_refused(string user, string password, string again)
    {
        Assert.Equal(TrayWords.ResetLineBreak, ResetRequest.Refusal(user, password, again));
    }

    [Fact]
    public void Two_passwords_that_differ_are_refused()
    {
        Assert.Equal(TrayWords.ResetDiffer, ResetRequest.Refusal("alex", "a long new password", "a long new Password"));
    }

    [Fact]
    public void The_file_is_the_username_the_password_and_the_nonce_on_three_lines()
    {
        var nonce = new string('a', 16) + new string('0', 16);
        var text = new ResetRequest("alex", "a long new password").FileText(nonce);

        Assert.Equal("alex\na long new password\n" + nonce + "\n", text);
        Assert.Equal(["alex", "a long new password", nonce, ""], text.Split('\n'));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0123")]
    [InlineData("0123456789ABCDEF0123456789abcdef")]
    [InlineData("0123456789abcdef0123456789abcdef0")]
    [InlineData("0123456789abcdef0123456789abcdeg")]
    public void A_nonce_that_is_not_32_lowercase_hex_characters_is_refused(string nonce)
    {
        Assert.Throws<ArgumentException>(() => new ResetRequest("alex", "a long new password").FileText(nonce));
    }

    [Fact]
    public void The_file_is_written_in_place_as_utf8_with_no_byte_order_mark()
    {
        using var folder = new TestFolder();
        var path = folder.File("reset.txt");
        var nonce = ResetRequest.NewNonce();
        var request = new ResetRequest("zoë", "a long new password");

        request.WriteTo(path, nonce);

        var bytes = File.ReadAllBytes(path);
        Assert.NotEqual(0xEF, bytes[0]);
        Assert.Equal(request.FileText(nonce), new System.Text.UTF8Encoding(false, true).GetString(bytes));
        Assert.Equal([path], Directory.GetFiles(folder.Path));
    }

    [Fact]
    public void A_request_with_a_line_break_never_becomes_a_file()
    {
        var nonce = ResetRequest.NewNonce();
        Assert.Throws<ArgumentException>(() => new ResetRequest("alex", "two\nlines").FileText(nonce));
    }

    [Fact]
    public void A_new_nonce_is_32_lowercase_hex_characters_and_new_each_time()
    {
        var a = ResetRequest.NewNonce();
        var b = ResetRequest.NewNonce();

        Assert.Matches("^[0-9a-f]{32}$", a);
        Assert.Equal(32, a.Length);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void The_outcome_words_are_the_specs()
    {
        Assert.Equal("Done. Sign in with the new password.", ResetRequest.OutcomeWords("applied", "alex"));
        Assert.Equal("No user is called alex.", ResetRequest.OutcomeWords("unknown_user", "alex"));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("missing")]
    [InlineData("already_applied")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Applied")]
    [InlineData("applied, but")]
    public void Any_other_outcome_says_the_password_could_not_be_set(string? outcome)
    {
        Assert.Equal("The password could not be set. Try again, or open the logs folder.",
            ResetRequest.OutcomeWords(outcome, "alex"));
    }

    [Fact]
    public void A_password_set_for_a_turned_off_user_says_they_cannot_sign_in_until_turned_back_on()
    {
        Assert.Equal("The password is set, but alex is turned off, so they cannot sign in until an administrator turns them back on.",
            ResetRequest.OutcomeWords("applied_turned_off", "alex"));
    }

    [Fact]
    public void A_password_set_while_password_sign_in_is_off_says_so()
    {
        Assert.Equal("The password is set, but password sign-in is turned off. Sign in with single sign-on, or ask an administrator to turn password sign-in on.",
            ResetRequest.OutcomeWords("applied_password_off", "alex"));
    }

    [Fact]
    public void An_outcome_word_followed_by_a_line_break_still_reads()
    {
        Assert.Equal(TrayWords.ResetDone, ResetRequest.OutcomeWords("applied\n", "alex"));
    }

    [Fact]
    public void Printing_a_request_never_shows_its_password()
    {
        var request = new ResetRequest("alex", "a long new password");

        var printed = request.ToString();

        Assert.DoesNotContain("a long new password", printed, StringComparison.Ordinal);
        Assert.Contains("alex", printed, StringComparison.Ordinal);
        Assert.Contains("(redacted)", printed, StringComparison.Ordinal);
        // A record's equality still holds the password: it is only never printed.
        Assert.NotEqual(request, new ResetRequest("alex", "another long password"));
    }

    [Fact]
    public void The_reset_files_have_the_specs_names()
    {
        Assert.Equal("reset.txt", ResetRequest.RequestFileName);
        Assert.Equal("reset-outcome.txt", ResetRequest.OutcomeFileName);
    }
}
