namespace Budgeting.Tray.Rules;

/// <summary>
/// Every sentence the tray shows, copied from docs/SPEC.md 4.34 and 4.35 (TrayWordsTests finds each in the spec). A
/// <c>{0}</c> is the port, a username or the display name, which comes from <c>APP_NAME</c> and is never written here.
/// </summary>
public static class TrayWords
{
    /// <summary>{0}: the port.</summary>
    public const string PortTaken = "Another program is using port {0}.";

    /// <summary>The icon's tooltip while the server migrates.</summary>
    public const string Upgrading = "Upgrading…";

    /// <summary>{0}: the display name.</summary>
    public const string UpgradingQuit = "{0} is upgrading and will quit when it finishes.";

    /// <summary>Quit before the server has answered, in its first 30 seconds. {0}: the display name.</summary>
    public const string StartingQuit = "{0} is starting and will quit when it is ready.";

    /// <summary>Use another port found every port of the range in use. {0} and {1}: the range's first and last port.</summary>
    public const string NoFreePort = "Every port from {0} to {1} is in use. Close a program using one, then choose Retry.";

    /// <summary>{0}: the display name.</summary>
    public const string Stopped = "{0} stopped. To see why, choose More, then Open logs folder.";

    /// <summary>The first start's question about backups.</summary>
    public const string BackupAsk =
        "Choose a folder for a daily copy of your budget. A OneDrive or other cloud folder keeps it safe if this PC is lost.";

    /// <summary>The first start's question when there is a Documents folder. {0}: <see cref="InstallIds.DefaultBackupFolderShown"/>.</summary>
    public const string BackupAskDefault =
        "Keep a daily copy of your budget in {0}? If Documents is in OneDrive or backed up, the copies are safe even if this PC is lost.";

    /// <summary>The menu entry while no backup folder is set.</summary>
    public const string BackupNotSet = "Backup folder… (not set)";

    /// <summary>The menu's line until a copy succeeds.</summary>
    public const string LastBackupFailed = "Last backup failed";

    /// <summary>
    /// The pages were not opened: another program still holds a connection a browser made at the server's port
    /// (<see cref="PortConnections"/>). {0}: the display name.
    /// </summary>
    public const string PortHeldElsewhere = "Another program was answering in {0}'s place. Close your browser, then choose Open.";

    /// <summary>{0}: the display name.</summary>
    public const string UpdateReady = "Update ready. It installs when you quit {0}, or choose Restart to update.";

    /// <summary>{0}: the display name. Restart to update could not start the update; the server started again.</summary>
    public const string UpdateFailed = "The update could not be installed. {0} will try again when you quit it.";

    /// <summary>Check for updates found nothing newer. {0}: the display name.</summary>
    public const string UpToDate = "{0} is up to date.";

    /// <summary>Check for updates could not reach the releases.</summary>
    public const string CheckFailed = "Could not check for updates. Try again later.";

    /// <summary>A reset that was applied.</summary>
    public const string ResetDone = "Done. Sign in with the new password.";

    /// <summary>{0}: the username typed.</summary>
    public const string ResetUnknownUser = "No user is called {0}.";

    /// <summary>The password was set for a user who is turned off, so they still cannot sign in. {0}: the username typed.</summary>
    public const string ResetDoneTurnedOff =
        "The password is set, but {0} is turned off, so they cannot sign in until an administrator turns them back on.";

    /// <summary>The password was set while password sign-in is off, so it cannot be used to sign in.</summary>
    public const string ResetDonePasswordOff =
        "The password is set, but password sign-in is turned off. Sign in with single sign-on, or ask an administrator to turn password sign-in on.";

    /// <summary>Any other reset outcome.</summary>
    public const string ResetFailed = "The password could not be set. Try again, or open the logs folder.";

    /// <summary>The notification each time the server is started again after exiting on its own. {0}: the display name.</summary>
    public const string RestartedNotice = "{0} stopped unexpectedly and was started again.";

    /// <summary>The notification of a failed backup, at most once a day.</summary>
    public const string BackupFailedNotice = "The daily backup could not be saved. Check the backup folder.";

    /// <summary>
    /// A press refused because the tray is busy (a question of its own open, or the server starting or stopping), as when
    /// the reset dialog's Reset password meets a start under way. {0}: the display name. Owner, 19 December 2026.
    /// </summary>
    public const string Busy = "{0} is busy. Try again in a moment.";

    /// <summary>
    /// One of the tray's event names is held by another Windows account, so this tray cannot start. {0}: the display name.
    /// Owner, 19 December 2026.
    /// </summary>
    public const string NameHeldElsewhere =
        "{0} is already running for another Windows account on this PC. Sign out of that account, then try again.";

    /// <summary>
    /// The tray's start failed for a reason of its own (the data folder or its lock file could not be used). {0}: the display
    /// name. Security review, 21 December 2026.
    /// </summary>
    public const string CouldNotStart = "{0} could not start because its data folder could not be used. Check that the folder is on this PC and that you may change it.";

    // The menu: Open, Restart to update, More and Quit at the top; More's entries after them, in their order.
    public const string Open = "Open";
    public const string RestartToUpdate = "Restart to update";
    public const string More = "More";
    public const string Quit = "Quit";
    public const string CheckForUpdates = "Check for updates";
    public const string ResetPassword = "Reset password…";
    public const string BackupFolder = "Backup folder…";
    public const string OpenLogsFolder = "Open logs folder";

    // The buttons of the port, stopped and backup questions.
    public const string Retry = "Retry";
    public const string UseAnotherPort = "Use another port";
    public const string StartAgain = "Start again";
    public const string ChooseFolder = "Choose folder…";
    public const string NotNow = "Not now";
    public const string UseThisFolder = "Use this folder";
    public const string ChooseAnother = "Choose another…";

    // The reset dialog's boxes and buttons.
    public const string ResetUsername = "Username";
    public const string ResetNewPassword = "New password";
    public const string ResetNewPasswordAgain = "New password again";
    public const string ResetConfirm = "Reset password";
    public const string Cancel = "Cancel";

    /// <summary>
    /// Under the reset dialog's boxes: a reset's other effect (docs/SPEC.md 4.34, 4.45). The tray cannot tell whether the
    /// person has two-step sign-in, so it says so to everyone.
    /// </summary>
    public const string ResetTurnsOffTwoStep = "If two-step sign-in is on for this person, this turns it off too.";

    // The reset dialog's refusals.
    public const string ResetEmpty = "Fill in every box.";
    public const string ResetLineBreak = "A username or password can't contain a line break.";
    public const string ResetDiffer = "The two passwords are not the same.";
}
