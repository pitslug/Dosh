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

    public void Tell(string text) => MessageBox.Show(text, displayName, MessageBoxButtons.OK, MessageBoxIcon.Information);

    public void CloseAll() => OpenDialogs.CloseAll();
}
