using Budgeting.Api.Logging;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// Where openfeed is (docs/SPEC.md 4.18): the issuer (discovery and the client assertion's <c>aud</c>), the data API (also
/// the <c>resource</c> sent on PAR, the code exchange and every refresh) and the consent address. Read once at start-up
/// from <see cref="IssuerKey"/>, <see cref="ApiKey"/> and <see cref="ConsentKey"/>, each defaulting when unset or empty.
/// A value that is not an absolute <c>https</c> address with a host and no user, query or fragment stops start-up with a
/// fixed Error event naming the setting (never the value), written before the throw.
/// </summary>
public sealed record BankFeedOptions(Uri Issuer, Uri Api, Uri Consent)
{
    public const string IssuerKey = "BANK_FEED_ISSUER";
    public const string ApiKey = "BANK_FEED_API";
    public const string ConsentKey = "BANK_FEED_CONSENT";

    public const string DefaultIssuer = "https://auth.openfeed.au";
    public const string DefaultApi = "https://api.openfeed.au";
    public const string DefaultConsent = "https://app.openfeed.au/grants/disclosure";

    /// <summary>The issuer as configured, less any trailing slash: what discovery's <c>issuer</c> (also less one) must equal.</summary>
    public string IssuerText => Issuer.OriginalString.TrimEnd('/');

    /// <summary>The data API as configured, less any trailing slash: the <c>resource</c> sent to the token endpoint.</summary>
    public string ApiText => Api.OriginalString.TrimEnd('/');

    /// <summary>
    /// Where an admin tops up openfeed credits: the consent address's origin with a trailing slash (by default
    /// <c>https://app.openfeed.au/</c>), carried by a link view whose connection's credits ran out.
    /// </summary>
    public string TopUpText => Consent.GetLeftPart(UriPartial.Authority) + "/";

    /// <summary>Reads the three settings, stopping start-up on a bad one.</summary>
    public static BankFeedOptions Read(IConfiguration configuration, ILogger logger)
    {
        return new BankFeedOptions(Setting(IssuerKey, DefaultIssuer), Setting(ApiKey, DefaultApi), Setting(ConsentKey, DefaultConsent));

        Uri Setting(string key, string fallback)
        {
            if (Parse(configuration[key], fallback) is { } uri) return uri;
            AppEvents.BankFeedSettingInvalid(logger, key);
            throw new InvalidOperationException(key + " must be an absolute https address.");
        }
    }

    /// <summary>The value trimmed (the default when unset or empty), or null when it is not an acceptable address.</summary>
    public static Uri? Parse(string? value, string fallback)
    {
        var text = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0) return null;
        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0) return null;
        return uri;
    }
}
