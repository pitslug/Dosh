using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>Where openfeed is (docs/SPEC.md 4.18): three settings with defaults, each an absolute https address, read at start-up.</summary>
public class BankFeedOptionsTests
{
    private static BankFeedOptions Read(params (string Key, string? Value)[] values) =>
        BankFeedOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build(),
            NullLogger.Instance);

    [Fact]
    public void Unset_or_empty_settings_take_openfeeds_addresses()
    {
        var options = Read((BankFeedOptions.ApiKey, "  "));

        Assert.Equal("https://auth.openfeed.au", options.IssuerText);
        Assert.Equal("https://api.openfeed.au", options.ApiText);
        Assert.Equal("https://app.openfeed.au/grants/disclosure", options.Consent.OriginalString);
        Assert.Equal("https://app.openfeed.au/", options.TopUpText);
    }

    [Fact]
    public void A_set_value_is_kept_as_written_once_trimmed()
    {
        var options = Read((BankFeedOptions.IssuerKey, " https://auth.feed.example "), (BankFeedOptions.ApiKey, "https://api.feed.example:8443"),
            (BankFeedOptions.ConsentKey, "https://app.feed.example/consent"));

        Assert.Equal("https://auth.feed.example", options.IssuerText);
        Assert.Equal("https://api.feed.example:8443", options.ApiText);
        Assert.Equal("https://app.feed.example/consent", options.Consent.OriginalString);
        Assert.Equal("https://app.feed.example/", options.TopUpText);
    }

    [Theory]
    [InlineData("http://auth.feed.example")]
    [InlineData("auth.feed.example")]
    [InlineData("/relative")]
    [InlineData("https://user:pw@auth.feed.example")]
    [InlineData("https://auth.feed.example?x=1")]
    [InlineData("https://auth.feed.example#frag")]
    [InlineData("ftp://auth.feed.example")]
    public void Anything_but_an_absolute_https_address_with_no_user_query_or_fragment_is_refused(string value)
    {
        foreach (var key in new[] { BankFeedOptions.IssuerKey, BankFeedOptions.ApiKey, BankFeedOptions.ConsentKey })
            Assert.Throws<InvalidOperationException>(() => Read((key, value)));
    }

    [Theory]
    [InlineData(BankFeedOptions.IssuerKey)]
    [InlineData(BankFeedOptions.ApiKey)]
    [InlineData(BankFeedOptions.ConsentKey)]
    public void A_bad_value_stops_start_up_with_a_fixed_error_naming_the_setting_and_never_the_value(string key)
    {
        using var app = new LoggedApp(true, (key, "http://wombat.feed.example"));

        Assert.ThrowsAny<Exception>(() => app.Client());

        var errors = app.Logs.Records.Where(r => r.Level >= LogLevel.Error && r.Category == "Budgeting.Api.Startup").ToList();
        Assert.True(errors.Count >= 2, string.Join("\n", errors.Select(e => e.Text)));
        Assert.Equal(key + " must be an absolute https address with no query or fragment; start-up stopped", errors[^2].Text);
        Assert.StartsWith("The app stopped with an error.", errors[^1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain(app.Logs.Records, r => (r.Formatted + r.Json).Contains("wombat", StringComparison.OrdinalIgnoreCase));
    }
}
