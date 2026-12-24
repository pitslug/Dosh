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
    public const string BudgetCategory = "Budgeting.Api.Budget";
    public const string BankFeedCategory = "Budgeting.Api.BankFeed";
    public const string FileImportCategory = "Budgeting.Api.FileImport";
    public const string UpdateCategory = "Budgeting.Api.Update";
    public const string AssistantCategory = "Budgeting.Api.Assistant";

    public static ILogger Logger(HttpContext http, string category) =>
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(category);

    // Sign-in. A failed attempt names the address only: the username may be a mistyped password.

    [LoggerMessage(Level = LogLevel.Information, Message = "Password sign-in succeeded {UserId} {Address}")]
    public static partial void SignInSucceeded(ILogger logger, Guid userId, string address);

    /// <summary>A browser signed in, or joined by an invite, with single sign-on. A link and a proof of who you are are not sign-ins.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Single sign-on succeeded {UserId} {Address}")]
    public static partial void SingleSignOnSucceeded(ILogger logger, Guid userId, string address);

    [LoggerMessage(Level = LogLevel.Information, Message = "Signed in to the app {UserId} {Address}")]
    public static partial void AppSignedIn(ILogger logger, Guid userId, string address);

    [LoggerMessage(Level = LogLevel.Information, Message = "Password sign-in failed {Address}")]
    public static partial void SignInFailed(ILogger logger, string address);

    [LoggerMessage(Level = LogLevel.Information, Message = "Password sign-in throttled {Address}")]
    public static partial void SignInThrottled(ILogger logger, string address);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fresh sign-in proof refused {UserId} {Address}")]
    public static partial void FreshSignInRefused(ILogger logger, Guid userId, string address);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fresh sign-in proof throttled {UserId} {Address}")]
    public static partial void FreshSignInThrottled(ILogger logger, Guid userId, string address);

    // Two-step sign-in (docs/SPEC.md 4.45): user ids and addresses only, never a code or a secret.

    [LoggerMessage(Level = LogLevel.Information, Message = "Two-step sign-in turned on {UserId} {Address}")]
    public static partial void SecondFactorOn(ILogger logger, Guid userId, string address);

    [LoggerMessage(Level = LogLevel.Information, Message = "Two-step sign-in turned off {UserId} {Address}")]
    public static partial void SecondFactorOff(ILogger logger, Guid userId, string address);

    [LoggerMessage(Level = LogLevel.Information, Message = "Two-step sign-in turned off by an administrator {UserId} {By} {Address}")]
    public static partial void SecondFactorOffByAdmin(ILogger logger, Guid userId, Guid? by, string address);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Two-step sign-in turned off by the recovery file {UserId}")]
    public static partial void SecondFactorOffByRecovery(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Two-step sign-in code wrong {UserId} {Address}")]
    public static partial void SecondFactorWrong(ILogger logger, Guid userId, string address);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Two-step sign-in: too many wrong codes {UserId} {Address}")]
    public static partial void SecondFactorTooMany(ILogger logger, Guid userId, string address);

    [LoggerMessage(Level = LogLevel.Information, Message = "Two-step sign-in backup code used {UserId} {Address} {Left} left")]
    public static partial void BackupCodeUsed(ILogger logger, Guid userId, string address, int left);

    [LoggerMessage(Level = LogLevel.Information, Message = "App sign-in confirmed in the browser {UserId}")]
    public static partial void AppSignInConfirmed(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "App sign-in cancelled in the browser {UserId}")]
    public static partial void AppSignInCancelled(ILogger logger, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Signed out {UserId}")]
    public static partial void SignedOut(ILogger logger, Guid? userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "First administrator created by set-up {UserId}")]
    public static partial void FirstAdminCreated(ILogger logger, Guid userId);

    // Sign-in hardening (docs/SPEC.md 4.1d): ids, counts, a client address or a type name only.

    [LoggerMessage(Level = LogLevel.Information, Message = "Signed out everywhere {UserId} {RowsRemoved}")]
    public static partial void SignedOutEverywhere(ILogger logger, Guid userId, int rowsRemoved);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Session rows not removed {FailureType} {Ids}")]
    public static partial void SessionRemovalFailed(ILogger logger, string failureType, int ids);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Day last used not recorded {UserId} {ExceptionType}")]
    public static partial void LastUsedNotRecorded(ILogger logger, Guid userId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Forwarded headers ignored from an address that is not a trusted proxy {Address}")]
    public static partial void ForwardedHeadersIgnored(ILogger logger, string address);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sign-in keys can be read by other users of this system {KeysDirectory}")]
    public static partial void KeysNotOwnerOnly(ILogger logger, string keysDirectory);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sign-in settings could not be reloaded {FailureType}")]
    public static partial void SettingsReloadFailed(ILogger logger, string failureType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Provider test throttled {By}")]
    public static partial void ProviderTestThrottled(ILogger logger, Guid? by);

    [LoggerMessage(Level = LogLevel.Error, Message = "No way to sign in: password sign-in is off and single sign-on is not set up. Set AUTH_PASSWORD_ENABLED=true, or finish setting up single sign-on, and restart.")]
    public static partial void NoWayToSignIn(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "TRUSTED_PROXIES has an entry that is neither an address nor a CIDR range; start-up stopped")]
    public static partial void TrustedProxiesMalformed(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "The sign-in settings version could not be stored in the database ({FailureType}); start-up stopped")]
    public static partial void SettingsVersionSeedFailed(ILogger logger, string failureType);

    // The snapshot taken before a migration (docs/SPEC.md 6.2), written in the start-up category. A snapshot is named by its
    // database name; never a connection string, user or password. A failure is named by its type and SQLSTATE code only.

    [LoggerMessage(Level = LogLevel.Information, Message = "Database snapshot taken before migrating {Snapshot} {PendingMigrations} {Version} {LastMigration}")]
    public static partial void SnapshotTaken(ILogger logger, string snapshot, int pendingMigrations, string version, string lastMigration);

    [LoggerMessage(Level = LogLevel.Information, Message = "Database snapshot reused before migrating {Snapshot} {PendingMigrations}")]
    public static partial void SnapshotReused(ILogger logger, string snapshot, int pendingMigrations);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A database snapshot marked pending is more than a day old, so it is left as it is and a fresh one is taken {Snapshot}")]
    public static partial void SnapshotPendingStale(ILogger logger, string snapshot);

    [LoggerMessage(Level = LogLevel.Information, Message = "Database snapshots marked good {Count}")]
    public static partial void SnapshotsMarkedGood(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Database snapshots with no readable note are kept and never reused {Count}")]
    public static partial void SnapshotsUnknown(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Older database snapshots dropped {Count}")]
    public static partial void SnapshotsPruned(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Database snapshots could not be marked good or dropped {FailureType}")]
    public static partial void SnapshotPruneFailed(ILogger logger, string failureType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DB_SNAPSHOT is off, so the migrations run with no snapshot of the database {PendingMigrations}")]
    public static partial void SnapshotSkippedBySetting(ILogger logger, int pendingMigrations);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A snapshot left without its note could not be dropped {Snapshot} {FailureType}")]
    public static partial void SnapshotNotDropped(ILogger logger, string snapshot, string failureType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A database snapshot file could not be renamed or deleted {Snapshot} {FailureType}")]
    public static partial void SnapshotFileNotChanged(ILogger logger, string snapshot, string failureType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No snapshot is taken for a sqlite data source given as a file: address. Give DB_SQLITE a plain file path to have one taken before each upgrade.")]
    public static partial void SqliteSnapshotUriSource(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "No snapshot of the database could be taken before migrating, so start-up stopped and nothing was migrated {FailureType}. The disk may be full, or the snapshots folder beside the database file may not be writable. Set DB_SNAPSHOT=off to skip the snapshot for this start.")]
    public static partial void SqliteSnapshotFailed(ILogger logger, string failureType);

    [LoggerMessage(Level = LogLevel.Error, Message = "This sqlite database was made by a development build and cannot be upgraded. Move it aside and start again.")]
    public static partial void SqliteMadeByDevelopmentBuild(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Another server is already using this sqlite database, so start-up stopped. Only one server may use a database file at a time.")]
    public static partial void SqliteHeldByAnotherServer(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "The sqlite database did not switch to write-ahead logging, so start-up stopped. Keep the database file on a local disk in a folder the app may write to.")]
    public static partial void SqliteJournalModeRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sqlite database could not be checkpointed when the server stopped {FailureType}; its -wal still holds recent changes, which the next start reads.")]
    public static partial void SqliteStopCheckpointFailed(ILogger logger, string failureType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sqlite database's checkpoint at the stop could not finish, because another connection to it was still open; the write-ahead log may not have been emptied.")]
    public static partial void SqliteStopCheckpointBusy(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "DB_SNAPSHOT must be on or off; start-up stopped")]
    public static partial void SnapshotSettingInvalid(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "DB_NAME contains a double quote or a NUL character, so no snapshot can be named for it; start-up stopped. Rename the database, or set DB_SNAPSHOT=off to skip the snapshot for this start.")]
    public static partial void SnapshotNameUnusable(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "The snapshot note cannot be written: the app version or a migration id holds a backslash, a ';' or an '='; start-up stopped. Set DB_SNAPSHOT=off to skip the snapshot for this start.")]
    public static partial void SnapshotNoteUnwritable(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "No snapshot of the database could be taken before migrating, so start-up stopped and nothing was migrated {FailureType} {SqlState}. Another program may be connected to the database (DB_NAME), or the user (DB_USER) may lack the right to create databases (CREATEDB). Set DB_SNAPSHOT=off to skip the snapshot for this start.")]
    public static partial void SnapshotFailed(ILogger logger, string failureType, string? sqlState);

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

    /// <summary><c>access</c> is the word <c>view</c> or <c>edit</c> (docs/SPEC.md 4.39).</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Budget given to person {UserId} {BudgetId} {Access} {By}")]
    public static partial void BudgetGiven(ILogger logger, Guid userId, Guid budgetId, string access, Guid? by);

    /// <summary>The access to a budget the person already had; <c>access</c> is what it is now, <c>view</c> or <c>edit</c>.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Budget access changed {UserId} {BudgetId} {Access} {By}")]
    public static partial void BudgetAccessChanged(ILogger logger, Guid userId, Guid budgetId, string access, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Budget taken from person {UserId} {BudgetId} {By}")]
    public static partial void BudgetTaken(ILogger logger, Guid userId, Guid budgetId, Guid? by);

    // The AI assistant's key (docs/SPEC.md 4.40): ids and fixed words only, never the key or its hash, an argument or a figure.

    [LoggerMessage(Level = LogLevel.Information, Message = "Assistant key made {BudgetId} {Replaced} {By}")]
    public static partial void AssistantKeyMade(ILogger logger, Guid budgetId, bool replaced, Guid? by);

    /// <summary><c>payees</c> is the word <c>on</c> or <c>off</c>.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Assistant payees and notes changed {BudgetId} {Payees} {By}")]
    public static partial void AssistantPayeesChanged(ILogger logger, Guid budgetId, string payees, Guid? by);

    /// <summary>Whether the assistant may categorise and approve (docs/SPEC.md 4.42); <c>changes</c> is the word <c>on</c> or <c>off</c>.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Assistant changes allowed {BudgetId} {Changes} {By}")]
    public static partial void AssistantChangesAllowed(ILogger logger, Guid budgetId, string changes, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Assistant turned off {BudgetId} {By}")]
    public static partial void AssistantTurnedOff(ILogger logger, Guid budgetId, Guid? by);

    /// <summary><c>tool</c> is one of the app's own tool names, or <c>(unknown)</c>.</summary>
    [LoggerMessage(Level = LogLevel.Debug, Message = "Assistant read {BudgetId} {Tool} {Ms}")]
    public static partial void AssistantRead(ILogger logger, Guid budgetId, string tool, long ms);

    /// <summary>
    /// One call of a tool that changes (docs/SPEC.md 4.42): <c>tool</c> is <c>categorise_transactions</c> or <c>approve_transactions</c>,
    /// <c>changed</c> how many rows its save changed (none when the save clashed) and <c>refused</c> how many it refused.
    /// </summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Assistant changed {BudgetId} {KeyId} {Tool} {Changed} {Refused}")]
    public static partial void AssistantChanged(ILogger logger, Guid budgetId, Guid keyId, string tool, int changed, int refused);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Day the assistant last used not recorded {BudgetId} {ExceptionType}")]
    public static partial void AssistantLastUsedNotRecorded(ILogger logger, Guid budgetId, string exceptionType);

    // Budgets.

    [LoggerMessage(Level = LogLevel.Information, Message = "Budget created {BudgetId} {By}")]
    public static partial void BudgetCreated(ILogger logger, Guid budgetId, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Budget deleted {BudgetId} {By}")]
    public static partial void BudgetDeleted(ILogger logger, Guid budgetId, Guid? by);

    /// <summary>A new budget took categories, payees or both from another (docs/SPEC.md 4.43): both ids, the two ticks and counts only, never a name.</summary>
    [LoggerMessage(Level = LogLevel.Information,
        Message = "Budget copied {BudgetId} {SourceId} {Categories} {Payees} {GroupCount} {CategoryCount} {NeedCount} {PayCount} {PayeeCount} {RuleCount} {LeftOut} {By}")]
    public static partial void BudgetCopied(ILogger logger, Guid budgetId, Guid sourceId, bool categories, bool payees, int groupCount, int categoryCount,
        int needCount, int payCount, int payeeCount, int ruleCount, int leftOut, Guid? by);

    /// <summary>The suggested list was added to a budget (docs/SPEC.md 4.38): counts only, never a name.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Suggested categories added {BudgetId} {Groups} {Categories} {By}")]
    public static partial void StarterCategoriesAdded(ILogger logger, Guid budgetId, int groups, int categories, Guid? by);

    // Import. A stop or refusal is logged by its code only: the stop message names accounts and categories. Accounts whose
    // source transactions do not add up to the source's balance are logged as a count, never by name or amount.

    [LoggerMessage(Level = LogLevel.Information, Message = "Import plans listed {Plans} {By}")]
    public static partial void ImportPlansListed(ILogger logger, int plans, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Import previewed {Accounts} {Categories} {Creates} {Updates} {Deletes} {Unbalanced} {By}")]
    public static partial void ImportPreviewed(ILogger logger, int accounts, int categories, int creates, int updates, int deletes, int unbalanced, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Import applied {Accounts} {Categories} {Creates} {Updates} {Deletes} {Unbalanced} {By}")]
    public static partial void ImportApplied(ILogger logger, int accounts, int categories, int creates, int updates, int deletes, int unbalanced, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Import stopped {Code} {By}")]
    public static partial void ImportStopped(ILogger logger, string code, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Import refused {Status} {Code} {By}")]
    public static partial void ImportRefused(ILogger logger, int status, string? code, Guid? by);

    // Budget data. Counts and ids only: never an amount, a name or a stored value.

    [LoggerMessage(Level = LogLevel.Information, Message = "Loan repayments made at start-up {Count}")]
    public static partial void LoanRepaymentsBackfilled(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loan next repayment dates handed to their needs at start-up {Count}")]
    public static partial void LoanDatesHandedToNeeds(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Loan repayments not made at start-up for a budget {BudgetId} {ExceptionType}")]
    public static partial void LoanRepaymentBackfillFailed(ILogger logger, Guid budgetId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Balancing rows marked at start-up {Count}")]
    public static partial void BalancingRowsBackfilled(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Balancing rows not marked at start-up for a budget {BudgetId} {ExceptionType}")]
    public static partial void BalancingBackfillFailed(ILogger logger, Guid budgetId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Provisional payees marked at start-up {Count}")]
    public static partial void ProvisionalPayeesBackfilled(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Provisional payees not marked at start-up for a budget {BudgetId} {ExceptionType}")]
    public static partial void ProvisionalPayeesBackfillFailed(ILogger logger, Guid budgetId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "The provisional payees step could not record that it ran {ExceptionType}; start-up stopped")]
    public static partial void ProvisionalPayeesNotRecorded(ILogger logger, string exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Stored row could not be read and was left out {Type} {Id}")]
    public static partial void UnreadableStoredRow(ILogger logger, string type, Guid id);

    /// <summary>
    /// A category change touched a stored row the budget engine refuses, so no past month's allocation was proposed to move with
    /// it (docs/SPEC.md 4.4): the number of whole transactions it changed and the exception's type name, nothing else.
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Allocation moves not proposed: a stored row the budget engine refuses {Count} {ExceptionType}")]
    public static partial void AllocationMovesNotProposed(ILogger logger, int count, string exceptionType);

    // Bank feed (docs/SPEC.md 4.17). The admin's id only: never a key, a modulus or a thumbprint.

    [LoggerMessage(Level = LogLevel.Information, Message = "Bank feed keys created {By}")]
    public static partial void BankFeedKeysCreated(ILogger logger, Guid by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bank feed keys replaced {By}")]
    public static partial void BankFeedKeysReplaced(ILogger logger, Guid by);

    /// <summary>A stored bank feed key could not be read, written once per stored value: a type name or a fixed word only.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Bank feed key could not be read {FailureType}")]
    public static partial void BankFeedKeyUnreadable(ILogger logger, string failureType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bank feed app IDs changed {By}")]
    public static partial void BankFeedAppChanged(ILogger logger, Guid? by);

    /// <summary>
    /// An openfeed call that did not come to Ok (docs/SPEC.md 4.18): the outcome and the HTTP status (none when no answer
    /// came) only. Never a body, a header value, a token, an address or an exception message.
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "openfeed call refused {Outcome} {Status}")]
    public static partial void BankFeedOpenfeedRefused(ILogger logger, string outcome, int? status);

    /// <summary>A bank feed address setting is not an absolute https address: the setting's name, never its value.</summary>
    [LoggerMessage(Level = LogLevel.Error, Message = "{Setting} must be an absolute https address with no query or fragment; start-up stopped")]
    public static partial void BankFeedSettingInvalid(ILogger logger, string setting);

    // Bank feed connections (docs/SPEC.md 4.18). These events carry ids, fixed codes and type names only: never a token, the
    // code, the state, a consent handle, a grant id, an institution or a return address. (The request log writes no query
    // string, so neither the code nor the state reaches it, and it masks the consent handle in the path: RequestLog.MaskedSegments.)

    [LoggerMessage(Level = LogLevel.Information, Message = "Bank feed connect started {By}")]
    public static partial void BankFeedConnectStarted(ILogger logger, Guid? by);

    /// <summary>A connect, callback or consent return that did not connect: its fixed refusal code (a problem or redirect code).</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Bank feed connect refused {Code} {By}")]
    public static partial void BankFeedConnectRefused(ILogger logger, string code, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bank feed connection waiting for consent {ConnectionId} {By}")]
    public static partial void BankFeedConsentAwaited(ILogger logger, Guid connectionId, Guid? by);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bank feed connected {ConnectionId} {By}")]
    public static partial void BankFeedConnected(ILogger logger, Guid connectionId, Guid? by);

    /// <summary>A bank feed save that lost a race (a row changed or removed meanwhile, or the same grant saved first): the exception's type name only.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Bank feed save lost {FailureType}")]
    public static partial void BankFeedSaveLost(ILogger logger, string failureType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bank feed connection removed {ConnectionId} {Links} {By}")]
    public static partial void BankFeedConnectionRemoved(ILogger logger, Guid connectionId, int links, Guid? by);

    // Pulling (docs/SPEC.md 4.18 "Pulling"): ids, counts, state words and type names only. Never an amount, a payee, a memo,
    // an account name, a bank account id or a token.

    /// <summary>One link's pull saved: its counts, which are logged and never stored.</summary>
    [LoggerMessage(Level = LogLevel.Information,
        Message = "Bank feed link pulled {LinkId} {Created} {Matched} {AlreadyIn} {PreviouslyDeleted} {Pending} {BeforeStart} {NoDate} {BadAmount} {NotAud} {NoId} {FromFile}")]
    public static partial void BankFeedLinkPulled(ILogger logger, Guid linkId, int created, int matched, int alreadyIn, int previouslyDeleted, int pending,
        int beforeStart, int noDate, int badAmount, int notAud, int noId, int fromFile);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bank feed pull skipped, already running {ConnectionId}")]
    public static partial void BankFeedPullBusy(ILogger logger, Guid connectionId);

    /// <summary>A connection's state or trouble changed: the new state's word, and whether trouble is now set.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Bank feed connection state {ConnectionId} {State} {Trouble}")]
    public static partial void BankFeedConnectionState(ILogger logger, Guid connectionId, string state, bool trouble);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bank feed link state {LinkId} {State}")]
    public static partial void BankFeedLinkState(ILogger logger, Guid linkId, string state);

    /// <summary>A link's rows could not be saved; the pull goes on with the other links. The exception's type name only.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Bank feed link save failed {LinkId} {FailureType}")]
    public static partial void BankFeedLinkSaveFailed(ILogger logger, Guid linkId, string failureType);

    /// <summary>One link's pull failed in a way nothing expected; it is that link's trouble and the other links go on. The exception's type name only.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Bank feed link pull failed {LinkId} {FailureType}")]
    public static partial void BankFeedLinkPullFailed(ILogger logger, Guid linkId, string failureType);

    /// <summary>A refresh token openfeed rotated could not be saved after every try: the connection will need a reconnect.</summary>
    [LoggerMessage(Level = LogLevel.Error, Message = "Bank feed rotated refresh token not saved {ConnectionId} {FailureType}")]
    public static partial void BankFeedTokenNotSaved(ILogger logger, Guid connectionId, string failureType);

    /// <summary>A scheduled pull of one connection failed; the others go on. The exception's type name only.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Bank feed pull failed {ConnectionId} {FailureType}")]
    public static partial void BankFeedPullFailed(ILogger logger, Guid connectionId, string failureType);

    /// <summary>A scheduled run could not list one budget's connections; the other budgets go on.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Bank feed budget pull failed {BudgetId} {FailureType}")]
    public static partial void BankFeedBudgetPullFailed(ILogger logger, Guid budgetId, string failureType);

    // Linking (docs/SPEC.md 4.18 "Link" and "Unlink"): ids and a flag only. Never a bank account id, a name or an amount.

    [LoggerMessage(Level = LogLevel.Information, Message = "Bank feed linked {LinkId} {ConnectionId} {AccountId} {StartingBalance}")]
    public static partial void BankFeedLinked(ILogger logger, Guid linkId, Guid connectionId, Guid accountId, bool startingBalance);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bank feed unlinked {LinkId} {AccountId} {By}")]
    public static partial void BankFeedUnlinked(ILogger logger, Guid linkId, Guid accountId, Guid? by);

    /// <summary>A link's start date moved earlier (docs/SPEC.md 4.18): its counts and the starting balance's word.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Bank feed start moved {LinkId} {Created} {AlreadyIn} {PreviouslyDeleted} {StartingBalance}")]
    public static partial void BankFeedStartMoved(ILogger logger, Guid linkId, int created, int alreadyIn, int previouslyDeleted, string startingBalance);
    [LoggerMessage(Level = LogLevel.Information, Message = "Bank feed scheduled run finished {Budgets} {Connections}")]
    public static partial void BankFeedRunFinished(ILogger logger, int budgets, int connections);

    // Bank file import (docs/SPEC.md 4.31): ids and counts only. Never the file's text, an amount, a payee, a date or a name.

    /// <summary>A bank file was imported into an account: its counts.</summary>
    [LoggerMessage(Level = LogLevel.Information,
        Message = "Bank file imported {AccountId} {Format} {Imported} {Restored} {Matched} {AlreadyHere} {SkippedFeed} {SkippedZero} {By}")]
    public static partial void FileImported(ILogger logger, Guid accountId, string format, int imported, int restored, int matched, int alreadyHere,
        int skippedFeed, int skippedZero, Guid? by);

    /// <summary>A bank file import's save failed on a clash (a row it held changed): answered 409, nothing saved. The exception's type name only.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Bank file import clashed {AccountId} {FailureType}")]
    public static partial void FileImportClashed(ILogger logger, Guid accountId, string failureType);

    // Update available (docs/SPEC.md 4.36): fixed words, a status or a type name. Never a body, a version or an address.

    [LoggerMessage(Level = LogLevel.Error, Message = "INSTALL_KIND must be server or windows; start-up stopped")]
    public static partial void InstallKindInvalid(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "UPDATE_CHECK must be on or off; start-up stopped")]
    public static partial void UpdateCheckSettingInvalid(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "UPDATE_REPOSITORY must be a GitHub owner and repository, as owner/name; start-up stopped")]
    public static partial void UpdateRepositoryInvalid(ILogger logger);

    /// <summary>A release check failed and the last answer is kept: GitHub's status, or the exception's type name, or a fixed word.</summary>
    [LoggerMessage(Level = LogLevel.Debug, Message = "Update check failed {Status} {FailureType}")]
    public static partial void UpdateCheckFailed(ILogger logger, int? status, string? failureType);

    // The Windows app (docs/SPEC.md 4.34): fixed words only.

    /// <summary>An administrator pressed Install (docs/SPEC.md 4.36) and the tray's update event was signalled.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Install asked of the tray {UserId}")]
    public static partial void UpdateInstallAsked(ILogger logger, Guid? userId);

    /// <summary>Install was pressed with an update ready, but this process was given no update event to signal.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Install could not reach the tray")]
    public static partial void UpdateInstallNoTray(ILogger logger);

    /// <summary>Install was pressed, but the tray did not take the request within the wait (it refused, or is not there).</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Install was not taken by the tray")]
    public static partial void UpdateInstallNotTaken(ILogger logger);

    /// <summary>An administrator pressed Check for updates (docs/SPEC.md 4.36) and a check was asked for (not one within the minute).</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Update check asked {UserId}")]
    public static partial void UpdateCheckAsked(ILogger logger, Guid? userId);

    /// <summary>Check for updates was pressed on Windows, but the tray's update check event could not be set.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Update check could not reach the tray")]
    public static partial void UpdateCheckNotSignalled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "STOP_WHEN_STDIN_CLOSES must be true or false; start-up stopped")]
    public static partial void StopWhenStdinClosesInvalid(ILogger logger);

    /// <summary>Standard input closed while <c>STOP_WHEN_STDIN_CLOSES</c> is on, so the app is stopping.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Standard input closed; stopping")]
    public static partial void StandardInputClosed(ILogger logger);

    /// <summary>Recovery's outcome could not be written to <c>AUTH_RESET_OUTCOME_FILE</c>: the exception's type name only.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "The recovery outcome could not be written {FailureType}")]
    public static partial void RecoveryOutcomeNotWritten(ILogger logger, string failureType);

    /// <summary>
    /// The Windows app closed connections that did not come from this Windows account (docs/SPEC.md 4.34): how many since the
    /// last such line, one line in ten minutes at most (<c>RefusalNotes</c>). Never which program.
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Connection refused: the program was not this Windows account's, or was run as administrator {Refused}")]
    public static partial void ConnectionRefused(ILogger logger, long refused);
}
