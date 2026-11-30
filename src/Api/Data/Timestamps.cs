namespace Budgeting.Api.Data;

/// <summary>
/// Postgres keeps timestamps to the microsecond, so a stored timestamp is cut to whole microseconds where it is made:
/// then the value an undo step holds equals the value read back from either database (docs/SPEC.md 4.14).
/// </summary>
public static class Timestamps
{
    public static DateTimeOffset ToMicroseconds(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.UtcTicks - utc.UtcTicks % 10, TimeSpan.Zero);
    }
}
