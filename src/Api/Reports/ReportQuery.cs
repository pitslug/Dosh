using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Reports;

/// <summary>The dates a report covers, as the server worked them out (docs/SPEC.md 4.28, "The filters").</summary>
/// <param name="Cut">True when <c>all</c> was cut to the 10 years ending today.</param>
public sealed record ReportDates(DateOnly From, DateOnly To, bool Cut);

/// <summary>
/// The reports' filters (docs/SPEC.md 4.28), read as text so every refusal is a 400 with code <c>bad_query</c>. The server turns
/// a range word into dates from today (the injected <see cref="TimeProvider"/>); the client works out no date.
/// </summary>
public static class ReportQuery
{
    public const string DefaultRange = "last-12-months";
    public const int MaxYears = 10;

    public const string RangeWords =
        "range must be this-month, last-month, last-3-months, last-6-months, last-12-months, this-year, last-year, this-fy, last-fy, all or custom.";
    public const string CustomNeedsBoth = "A custom range needs both from and to.";
    public const string DatesOnlyWithCustom = "Dates need the Custom range.";
    public const string StartAfterEnd = "The start date must be on or before the end date.";
    public const string TooFarApart = "Choose dates no more than 10 years apart.";
    public const string AccountsWords = "accounts must be a comma-separated list of account ids.";
    public const string ByWords = "by must be category or payee.";
    public const string MonthWords = "month must be a month, as yyyy-MM.";

    private static readonly string[] Words =
        ["this-month", "last-month", "last-3-months", "last-6-months", "last-12-months", "this-year", "last-year", "this-fy", "last-fy", "all", "custom"];

    private static ApiProblem Bad(string detail) => ApiProblem.BadInput(detail, TransactionQueries.BadQueryCode);

    /// <summary>
    /// The earliest <c>from</c> a range ending on <paramref name="to"/> may have: the 10 years ending then. Custom dates are judged
    /// against it and <c>all</c> is cut to it, so the two never disagree (a 29 February included).
    /// </summary>
    public static DateOnly EarliestFrom(DateOnly to) => to.AddYears(-MaxYears);

    /// <summary>
    /// Reads <c>range</c>, <c>from</c> and <c>to</c>, refusing before anything is read from the database. <c>all</c> reads the
    /// budget's earliest transaction and valuation dates, two single-row reads.
    /// </summary>
    public static async Task<ReportDates> DatesAsync(IQueryCollection query, DateOnly today, AppDbContext db)
    {
        var range = Text(query, "range") is { Length: > 0 } given ? given : DefaultRange;
        if (!Words.Contains(range, StringComparer.Ordinal)) throw Bad(RangeWords);
        var fromText = Text(query, "from");
        var toText = Text(query, "to");
        var hasFrom = !string.IsNullOrWhiteSpace(fromText);
        var hasTo = !string.IsNullOrWhiteSpace(toText);

        if (range != "custom")
        {
            if (hasFrom || hasTo) throw Bad(DatesOnlyWithCustom);
            return range == "all" ? await AllAsync(today, db) : new ReportDates(WordStart(range, today), WordEnd(range, today), false);
        }

        if (!hasFrom || !hasTo) throw Bad(CustomNeedsBoth);
        var from = TransactionQueries.ParseDate(fromText, "from")!.Value;
        var to = TransactionQueries.ParseDate(toText, "to")!.Value;
        if (from > to) throw Bad(StartAfterEnd);
        if (from < EarliestFrom(to)) throw Bad(TooFarApart);
        return new ReportDates(from, to, false);
    }

    private static DateOnly First(DateOnly day) => new(day.Year, day.Month, 1);

    /// <summary>The first day of the financial year (1 July to 30 June) holding <paramref name="day"/>.</summary>
    private static DateOnly FinancialYearStart(DateOnly day) => new(day.Month >= 7 ? day.Year : day.Year - 1, 7, 1);

    private static DateOnly WordStart(string range, DateOnly today) => range switch
    {
        "this-month" => First(today),
        "last-month" => First(today).AddMonths(-1),
        "last-3-months" => First(today).AddMonths(-2),
        "last-6-months" => First(today).AddMonths(-5),
        "last-12-months" => First(today).AddMonths(-11),
        "this-year" => new DateOnly(today.Year, 1, 1),
        "last-year" => new DateOnly(today.Year - 1, 1, 1),
        "this-fy" => FinancialYearStart(today),
        "last-fy" => FinancialYearStart(today).AddYears(-1),
        _ => throw new ArgumentOutOfRangeException(nameof(range), range, null),
    };

    /// <summary>A range word never reaches past today: the words for a finished period end on its last day, the rest on today.</summary>
    private static DateOnly WordEnd(string range, DateOnly today) => range switch
    {
        "last-month" => First(today).AddDays(-1),
        "last-year" => new DateOnly(today.Year - 1, 12, 31),
        "last-fy" => FinancialYearStart(today).AddDays(-1),
        _ => today,
    };

    /// <summary>
    /// From the first day of the month of the budget's earliest transaction or valuation to today (today's month alone when there
    /// are none, or when everything stored is dated after today), cut to the 10 years ending today.
    /// </summary>
    private static async Task<ReportDates> AllAsync(DateOnly today, AppDbContext db)
    {
        var firstRow = await db.Set<Transaction>().AsNoTracking().OrderBy(t => t.Date).Select(t => (DateOnly?)t.Date).FirstOrDefaultAsync();
        var firstValuation = await db.Set<Valuation>().AsNoTracking().OrderBy(v => v.Date).Select(v => (DateOnly?)v.Date).FirstOrDefaultAsync();
        var earliest = today;
        foreach (var date in new[] { firstRow, firstValuation })
            if (date is DateOnly d && d < earliest) earliest = d;
        var from = First(earliest);
        var limit = EarliestFrom(today);
        return from < limit ? new ReportDates(limit, today, true) : new ReportDates(from, today, false);
    }

    /// <summary>Spending's <c>by</c>: <c>category</c> (the default) or <c>payee</c>.</summary>
    public static bool ByPayee(IQueryCollection query) => Text(query, "by") switch
    {
        null or "" or "category" => false,
        "payee" => true,
        _ => throw Bad(ByWords),
    };

    /// <summary>
    /// Spending's <c>month</c>, <c>yyyy-MM</c>, null when left out. Whether it names a column of the answer is the report's to judge
    /// (a month outside the range is ignored).
    /// </summary>
    public static string? Month(IQueryCollection query)
    {
        if (Text(query, "month") is not string text) return null;
        return DateOnly.TryParseExact(text + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out _) && text.Length == 7 ? text : throw Bad(MonthWords);
    }

    /// <summary>
    /// The accounts a report reads: left out, <paramref name="byDefault"/>; empty, none; otherwise every id, each of which must be
    /// one of <paramref name="accounts"/> (the budget's accounts, loaded through the budget filter), so another budget's id is
    /// refused exactly as an unknown one. Answered in the side panel's order.
    /// </summary>
    public static IReadOnlyList<Account> Accounts(IQueryCollection query, IReadOnlyList<Account> accounts, Func<Account, bool> byDefault)
    {
        if (!query.TryGetValue("accounts", out var values)) return accounts.Where(byDefault).ToList();
        var text = values.Count == 1 ? values[0] ?? "" : throw Bad("accounts must be given once.");
        if (text.Length == 0) return [];
        var byId = accounts.ToDictionary(a => a.Id);
        var chosen = new HashSet<Guid>();
        foreach (var part in text.Split(','))
        {
            if (!Guid.TryParseExact(part, "D", out var id)) throw Bad(AccountsWords);
            if (!byId.ContainsKey(id)) throw Bad($"There is no account with id {id}.");
            chosen.Add(id);
        }
        return accounts.Where(a => chosen.Contains(a.Id)).ToList();
    }

    /// <summary>A filter's text, null when left out; a filter given more than once is refused.</summary>
    public static string? Text(IQueryCollection query, string name) =>
        query.TryGetValue(name, out var values) ? values.Count == 1 ? values[0] : throw Bad($"{name} must be given once.") : null;
}
