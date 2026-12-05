using Budgeting.Api.Infrastructure;
using Budgeting.Engine;

namespace Budgeting.Api.Accounts;

/// <summary>
/// The dates the API accepts. The budget is worked out month by month from the earliest data to the latest, so a
/// single default (0001-01-01) or far-future date would make every request walk tens of thousands of months.
/// </summary>
public static class DateBounds
{
    public static readonly DateOnly Min = new(1900, 1, 1);
    public static readonly DateOnly Max = new(2999, 12, 31);

    /// <summary>Returns the date, or refuses it with a 400 naming the field.</summary>
    public static DateOnly Check(DateOnly date, string field) =>
        date < Min || date > Max
            ? throw ApiProblem.BadInput($"{field} must be between {Min:yyyy-MM-dd} and {Max:yyyy-MM-dd}.")
            : date;

    /// <summary>Returns the month, or refuses it with a 400.</summary>
    public static YearMonth CheckMonth(YearMonth month) =>
        month < YearMonth.From(Min) || month > YearMonth.From(Max)
            ? throw ApiProblem.BadInput($"The month must be between {YearMonth.From(Min)} and {YearMonth.From(Max)}.")
            : month;
}
