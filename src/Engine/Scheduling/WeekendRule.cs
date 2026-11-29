namespace Budgeting.Engine.Scheduling;

/// <summary>What to do with a scheduled date that lands on a Saturday or Sunday. Public holidays are not considered.</summary>
public enum WeekendRule
{
    /// <summary>Leave weekend dates where they are.</summary>
    None = 0,

    /// <summary>Move a Saturday or Sunday back to the Friday before.</summary>
    PreviousWeekday = 1,

    /// <summary>Move a Saturday or Sunday forward to the Monday after.</summary>
    NextWeekday = 2,
}

/// <summary>Which occurrence of a weekday in a month, for <see cref="MonthlyNthWeekday"/>.</summary>
public enum WeekOfMonth
{
    /// <summary>The first such weekday of the month.</summary>
    First = 1,

    /// <summary>The second such weekday of the month.</summary>
    Second = 2,

    /// <summary>The third such weekday of the month.</summary>
    Third = 3,

    /// <summary>The fourth such weekday of the month.</summary>
    Fourth = 4,

    /// <summary>The last such weekday of the month (the fourth or fifth).</summary>
    Last = 5,
}
