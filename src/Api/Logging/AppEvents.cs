namespace Budgeting.Api.Logging;

/// <summary>
/// The events written at information (docs/SPEC.md 6.1). Each is one line of ids and counts: never a name, amount, memo,
/// username, token or message text. <c>By</c> is the id of the signed-in person who did it.
/// </summary>
public static partial class AppEvents
{
    public const string SignInCategory = "Budgeting.Api.SignIn";
    public const string PeopleCategory = "Budgeting.Api.People";
    public const string BudgetsCategory = "Budgeting.Api.Budgets";
    public const string ImportCategory = "Budgeting.Api.Import";

    public static ILogger Logger(HttpContext http, string category) =>
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(category);

    // Sign-in. A failed attempt names the address only: the username may be a mistyped password.

    [LoggerMessage(Level = LogLevel.Information, Message = "Password sign-in succeeded {UserId}")]
    public static partial void SignInSucceeded(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Password sign-in failed {Address}")]
    public static partial void SignInFailed(ILogger logger, string address);

    [LoggerMessage(Level = LogLevel.Information, Message = "Password sign-in throttled {Address}")]
    public static partial void SignInThrottled(ILogger logger, string address);

    [LoggerMessage(Level = LogLevel.Information, Message = "Signed out {UserId}")]
    public static partial void SignedOut(ILogger logger, Guid? userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "First administrator created by set-up {UserId}")]
    public static partial void FirstAdminCreated(ILogger logger, Guid userId);

    // People and who may see which budget.

    [LoggerMessage(Level = LogLevel.Information, Message = "Person created {UserId} {Admin} {By}")]
    public static partial void PersonCreated(ILogger logger, Guid userId, bool admin, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Person made admin {UserId} {By}")]
    public static partial void PersonMadeAdmin(ILogger logger, Guid userId, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Person no longer admin {UserId} {By}")]
    public static partial void PersonNoLongerAdmin(ILogger logger, Guid userId, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Person disabled {UserId} {By}")]
    public static partial void PersonDisabled(ILogger logger, Guid userId, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Person re-enabled {UserId} {By}")]
    public static partial void PersonReEnabled(ILogger logger, Guid userId, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Budget given to person {UserId} {BudgetId} {By}")]
    public static partial void BudgetGiven(ILogger logger, Guid userId, Guid budgetId, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Budget taken from person {UserId} {BudgetId} {By}")]
    public static partial void BudgetTaken(ILogger logger, Guid userId, Guid budgetId, Guid? by);

    // Budgets.

    [LoggerMessage(Level = LogLevel.Information, Message = "Budget created {BudgetId} {By}")]
    public static partial void BudgetCreated(ILogger logger, Guid budgetId, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Budget deleted {BudgetId} {By}")]
    public static partial void BudgetDeleted(ILogger logger, Guid budgetId, Guid? by);

    // Import. A stop or refusal is logged by its code only: the stop message names accounts and categories.

    [LoggerMessage(Level = LogLevel.Information, Message = "Import plans listed {Plans} {By}")]
    public static partial void ImportPlansListed(ILogger logger, int plans, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Import previewed {Accounts} {Categories} {Creates} {Updates} {Deletes} {By}")]
    public static partial void ImportPreviewed(ILogger logger, int accounts, int categories, int creates, int updates, int deletes, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Import applied {Accounts} {Categories} {Creates} {Updates} {Deletes} {By}")]
    public static partial void ImportApplied(ILogger logger, int accounts, int categories, int creates, int updates, int deletes, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Import stopped {Code} {By}")]
    public static partial void ImportStopped(ILogger logger, string code, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Import refused {Status} {Code} {By}")]
    public static partial void ImportRefused(ILogger logger, int status, string? code, Guid? by);
}
