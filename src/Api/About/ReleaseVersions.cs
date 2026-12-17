namespace Budgeting.Api.About;

/// <summary>
/// The shapes of a version and their order (docs/SPEC.md 4.16 and 4.36). A release is <c>X.Y.Z</c> with no leading zeros
/// and nothing after the patch number; a Windows test build is a release shape followed by <c>-test.n</c>. Order is
/// semantic-version order: a pre-release sorts below its release, numeric identifiers compare as numbers, and build
/// metadata (after <c>+</c>) is ignored. Written by hand rather than with a pattern, so only ASCII digits count and no
/// trailing line break slips through an end anchor.
/// </summary>
public static class ReleaseVersions
{
    private const string TestPrefix = "-test.";

    /// <summary>Exactly <c>X.Y.Z</c>: three numbers, no leading zeros, nothing else.</summary>
    public static bool IsRelease(string v)
    {
        var parts = v.Split('.');
        return parts.Length == 3 && parts.All(IsNumber);
    }

    /// <summary>A release shape followed by <c>-test.n</c>, <c>n</c> a number with no leading zero.</summary>
    public static bool IsTest(string v)
    {
        var at = v.IndexOf(TestPrefix, StringComparison.Ordinal);
        return at > 0 && IsRelease(v[..at]) && IsNumber(v[(at + TestPrefix.Length)..]);
    }

    /// <summary>
    /// Semantic-version order of two versions (negative, zero or positive). A version that does not read as one sorts below
    /// every version that does; two such compare equal.
    /// </summary>
    public static int Compare(string a, string b)
    {
        var x = Parse(a);
        var y = Parse(b);
        if (x is null || y is null) return (x is null ? 0 : 1) - (y is null ? 0 : 1);
        for (var i = 0; i < 3; i++)
        {
            var c = CompareNumbers(x.Value.Core[i], y.Value.Core[i]);
            if (c != 0) return c;
        }

        var (p, q) = (x.Value.Pre, y.Value.Pre);
        if (p.Length == 0 || q.Length == 0) return (p.Length == 0 ? 1 : 0) - (q.Length == 0 ? 1 : 0);
        for (var i = 0; i < Math.Min(p.Length, q.Length); i++)
        {
            var c = CompareIdentifiers(p[i], q[i]);
            if (c != 0) return c;
        }
        return p.Length.CompareTo(q.Length);
    }

    /// <summary>
    /// The candidate, when it is a release or test version above the running one; otherwise null. A running version that
    /// does not read as a version is offered nothing.
    /// </summary>
    public static string? Newer(string running, string? candidate)
    {
        if (candidate is null || !(IsRelease(candidate) || IsTest(candidate))) return null;
        if (Parse(running) is null) return null;
        return Compare(candidate, running) > 0 ? candidate : null;
    }

    /// <summary>The three numbers and the pre-release identifiers, or null when the text is not a semantic version.</summary>
    private static (string[] Core, string[] Pre)? Parse(string v)
    {
        var plus = v.IndexOf('+');
        if (plus >= 0) v = v[..plus];
        var dash = v.IndexOf('-');
        var core = (dash >= 0 ? v[..dash] : v).Split('.');
        if (core.Length != 3 || !core.All(IsNumber)) return null;
        if (dash < 0) return (core, []);
        var pre = v[(dash + 1)..].Split('.');
        if (pre.Any(p => p.Length == 0 || !p.All(c => IsAsciiLetterOrDigit(c) || c == '-'))) return null;
        return (core, pre);
    }

    private static bool IsAsciiLetterOrDigit(char c) => c is >= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    /// <summary>One or more ASCII digits with no leading zero (a lone zero is fine).</summary>
    private static bool IsNumber(string s) => s.Length > 0 && s.All(c => c is >= '0' and <= '9') && (s.Length == 1 || s[0] != '0');

    private static bool IsDigits(string s) => s.Length > 0 && s.All(c => c is >= '0' and <= '9');

    /// <summary>Two digit strings as numbers, of any length.</summary>
    private static int CompareNumbers(string a, string b)
    {
        a = a.TrimStart('0');
        b = b.TrimStart('0');
        return a.Length != b.Length ? a.Length.CompareTo(b.Length) : Math.Sign(string.CompareOrdinal(a, b));
    }

    /// <summary>Numeric identifiers as numbers and below alphanumeric ones; alphanumeric ones in ASCII order.</summary>
    private static int CompareIdentifiers(string a, string b)
    {
        bool x = IsDigits(a), y = IsDigits(b);
        if (x && y) return CompareNumbers(a, b);
        if (x != y) return x ? -1 : 1;
        return Math.Sign(string.CompareOrdinal(a, b));
    }
}
