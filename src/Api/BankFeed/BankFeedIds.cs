namespace Budgeting.Api.BankFeed;

/// <summary>
/// The fixed shapes of the outside ids the bank feed keeps or puts in a request (docs/SPEC.md 4.18). Each is checked by a
/// plain character walk, so no pattern can match a trailing newline or anything else it was not written for.
/// </summary>
public static class BankFeedIds
{
    public const string ClientIdPrefix = "app-";
    public const int MaxBankAccountIdLength = 200;

    /// <summary>openfeed's OAuth client ID: exactly <c>app-</c> followed by a lower-case UUID.</summary>
    public static bool IsClientId(string value) =>
        value.StartsWith(ClientIdPrefix, StringComparison.Ordinal) && IsUuid(value.AsSpan(ClientIdPrefix.Length), upperAllowed: false);

    /// <summary>openfeed's App ID (the bare id sent to the consent screen): a lower-case UUID.</summary>
    public static bool IsAppId(string value) => IsUuid(value, upperAllowed: false);

    /// <summary>A disclosure grant id: a UUID (hex digits in either case).</summary>
    public static bool IsGrantId(string value) => IsUuid(value, upperAllowed: true);

    /// <summary>A bank account id as openfeed lists it: 1 to 200 of <c>A-Z a-z 0-9 _ = -</c>, safe to put raw in a path.</summary>
    public static bool IsBankAccountId(string value)
    {
        if (value.Length is 0 or > MaxBankAccountIdLength) return false;
        foreach (var c in value)
        {
            if (!(c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '=' or '-')) return false;
        }
        return true;
    }

    /// <summary>8-4-4-4-12 hex digits with hyphens, 36 characters.</summary>
    private static bool IsUuid(ReadOnlySpan<char> s, bool upperAllowed)
    {
        if (s.Length != 36) return false;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (i is 8 or 13 or 18 or 23)
            {
                if (c != '-') return false;
            }
            else if (!(c is (>= '0' and <= '9') or (>= 'a' and <= 'f') || (upperAllowed && c is >= 'A' and <= 'F')))
            {
                return false;
            }
        }
        return true;
    }
}
