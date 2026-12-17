namespace Budgeting.Tray.Rules;

/// <summary>
/// The ports the tray chooses from (docs/SPEC.md 4.34 "Port"): the first start takes the first free one and stores it;
/// Use another port takes the next free one after the stored port.
/// </summary>
public static class Ports
{
    /// <summary>The first port of the range.</summary>
    public const int First = 47815;

    /// <summary>The last port of the range.</summary>
    public const int Last = 47835;

    /// <summary>The first port of the range that <paramref name="isFree"/> says is free, or null when none is.</summary>
    public static int? FirstFree(Func<int, bool> isFree)
    {
        for (var port = First; port <= Last; port++)
            if (isFree(port)) return port;
        return null;
    }

    /// <summary>
    /// The next free port after <paramref name="current"/>, wrapping within the range; never <paramref name="current"/>
    /// itself, and null when no other port of the range is free. A current port outside the range gives the first free one.
    /// </summary>
    public static int? NextFree(int current, Func<int, bool> isFree)
    {
        if (current is < First or > Last) return FirstFree(isFree);
        const int count = Last - First + 1;
        for (var step = 1; step < count; step++)
        {
            var port = First + (current - First + step) % count;
            if (isFree(port)) return port;
        }
        return null;
    }
}
