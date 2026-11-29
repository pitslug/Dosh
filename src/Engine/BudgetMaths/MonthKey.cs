namespace Budgeting.Engine.BudgetMaths;

/// <summary>
/// Helpers for months written as a yyyymm number (202612 is December 2026), the form the database stores.
/// Stand-in until the engine's YearMonth type is joined in.
/// </summary>
public static class MonthKey
{
    /// <summary>The month a date falls in.</summary>
    public static int From(DateOnly date) => date.Year * 100 + date.Month;

    /// <summary>True when the number is a real month: year 1 to 9999, month 1 to 12.</summary>
    public static bool IsValid(int month) => month / 100 is >= 1 and <= 9999 && month % 100 is >= 1 and <= 12;

    /// <summary>The month after.</summary>
    public static int Next(int month) => month % 100 == 12 ? (month / 100 + 1) * 100 + 1 : month + 1;

    /// <summary>Throws <see cref="ArgumentException"/> unless the month is valid.</summary>
    public static void Validate(int month, string paramName)
    {
        if (!IsValid(month)) throw new ArgumentException($"{month} is not a yyyymm month.", paramName);
    }
}
