using System.Security.Cryptography;
using System.Text;
using Budgeting.Api.Accounts;
using Budgeting.Api.Scheduled;
using static System.FormattableString;

namespace Budgeting.Api.Categories;

/// <summary>
/// The need read's stamp of what is stored (docs/SPEC.md 4.9, "A category's need"): the <c>Need</c> row's kind, amount and
/// mode, or the need by a date's amount, mode, active state and whole schedule (start date, pattern and every field it reads,
/// weekend rule and offset, and a one-off's save-from month), or nothing, and the category's priority, which the window also writes. Content only: no id of
/// the row, the category or the budget enters it, so two needs stored alike have one stamp and a stamp means the same in
/// every request.
/// </summary>
public static class NeedStamp
{
    /// <summary>The stamp of what the reads show: the <c>Need</c> row when there is one, else the need by a date, else none; with the priority.</summary>
    public static string Of(Need? row, ScheduledItem? bill, CategoryPriority priority)
    {
        var need = row is not null
            ? Invariant($"need|{(int)row.Kind}|{row.AmountCents}|{(int)row.Mode}")
            : bill is not null
                ? Invariant($"bill|{bill.AmountCents}|{(int)bill.Mode}|{bill.IsActive}|{bill.StartDate:yyyy-MM-dd}|{(int)bill.Pattern}|{bill.Anchor:yyyy-MM-dd}|{bill.EveryN}|{bill.DayOfMonth}|{bill.SecondDayOfMonth}|{(int?)bill.Nth}|{(int?)bill.Weekday}|{bill.OffsetDays}|{(int)bill.WeekendRule}")
                    // A one-off's save-from month; added only when set, so the stamp of every need that repeats is as it was.
                    + (bill.SaveFrom is { } saveFrom ? Invariant($"|saveFrom|{saveFrom:yyyy-MM-dd}") : "")
                : "none";
        var text = Invariant($"{need}|priority|{(int)priority}");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
    }
}

/// <summary>
/// Whether a need covers a loan's repayments over a year (docs/SPEC.md 4.9, the preview's <c>coversLoan</c>): what the need
/// asks for in a year, at least the repayment times the loan's repayments a year (52, 26 or 12). A weekly need is 52 a year,
/// fortnightly 26, monthly 12; a need by a date counts its pattern: every n weeks 52/n, a monthly pattern every n months
/// 12/n, twice a month 24/n, a one-off none. An inactive need by a date, or none, asks for nothing. Worked in integers, cross-multiplied.
/// </summary>
public static class NeedCover
{
    public static bool Covers(NeedChoice kind, long amountCents, ScheduledItem? bill, long repaymentCents, LoanFrequency frequency)
    {
        var (perYear, everyN) = kind switch
        {
            NeedChoice.Weekly => (52, 1),
            NeedChoice.Fortnightly => (26, 1),
            NeedChoice.Monthly => (12, 1),
            NeedChoice.ByDate when bill is { IsActive: true } => bill.Pattern switch
            {
                SchedulePatternKind.EveryNWeeks => (52, Math.Max(1, bill.EveryN ?? 1)),
                SchedulePatternKind.TwiceMonthly => (24, Math.Max(1, bill.EveryN ?? 1)),
                // A one-off asks for no repayments a year (and is never a loan's repayment: ScheduledRules.OneOffRefusalAsync).
                SchedulePatternKind.Once => (0, 1),
                _ => (12, Math.Max(1, bill.EveryN ?? 1)),
            },
            _ => (0, 1),
        };
        var loanPerYear = frequency switch { LoanFrequency.Weekly => 52, LoanFrequency.Fortnightly => 26, _ => 12 };
        return (Int128)amountCents * perYear >= (Int128)repaymentCents * loanPerYear * everyN;
    }
}
