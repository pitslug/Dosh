using Budgeting.Tray.Rules;

namespace Budgeting.Tray;

/// <summary>The tray's questions as Windows Forms dialogs, each titled with the display name.</summary>
internal sealed class TrayDialogs(string displayName, Action openLogsFolder) : ITrayDialogs
{
    public PortChoice AskPort(int port) => PortDialog.Ask(displayName, port, openLogsFolder);

    public int Ask(string text, IReadOnlyList<string> buttons) => Question.Ask(displayName, text, buttons);

    public string? ChooseFolder(string? startAt)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = displayName + ": " + TrayWords.BackupFolder.TrimEnd('…'),
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        if (startAt is not null) dialog.InitialDirectory = startAt;
        return dialog.ShowDialog() == DialogResult.OK ? dialog.SelectedPath : null;
    }

    public ResetRequest? AskReset(Func<string?> refuseNow) => ResetDialog.Ask(displayName, refuseNow);

    /// <summary>A question with one answer, never a message box: that opens behind the window in use, and CloseAll cannot close it.</summary>
    public void Tell(string text) => Question.Ask(displayName, text, ["OK"]);

    public void CloseAll() => OpenDialogs.CloseAll();
}
