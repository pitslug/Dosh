using Budgeting.Tray.Rules;

namespace Budgeting.Tray;

/// <summary>
/// Reset password (docs/SPEC.md 4.34): a username and a new password twice. It refuses only what
/// <see cref="ResetRequest.Refusal"/> refuses; the server judges the password. The boxes are emptied when the request is
/// taken or the dialog closes, and the password is never kept anywhere else.
/// </summary>
internal sealed class ResetDialog : Form
{
    private readonly TextBox username = new() { Width = 260 };
    private readonly TextBox password = new() { Width = 260, UseSystemPasswordChar = true };
    private readonly TextBox again = new() { Width = 260, UseSystemPasswordChar = true };
    private readonly Label refusal = new() { AutoSize = true, ForeColor = Color.Firebrick, MaximumSize = new Size(360, 0) };

    private readonly Func<string?> refuseNow;

    /// <param name="refuseNow">Asked on OK: words when the tray cannot take the request now (busy), otherwise null.</param>
    public ResetDialog(string displayName, Func<string?> refuseNow)
    {
        this.refuseNow = refuseNow;
        Text = displayName + ": " + TrayWords.ResetPassword.TrimEnd('…');
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
        AddRow(grid, TrayWords.ResetUsername, username);
        AddRow(grid, TrayWords.ResetNewPassword, password);
        AddRow(grid, TrayWords.ResetNewPasswordAgain, again);
        var twoStep = new Label { Text = TrayWords.ResetTurnsOffTwoStep, AutoSize = true, MaximumSize = new Size(360, 0), Margin = new Padding(0, 6, 0, 6) };
        grid.Controls.Add(twoStep);
        grid.SetColumnSpan(twoStep, 2);
        grid.Controls.Add(refusal);
        grid.SetColumnSpan(refusal, 2);

        var ok = new Button { Text = TrayWords.ResetConfirm, AutoSize = true, MinimumSize = new Size(88, 0) };
        var cancel = new Button { Text = TrayWords.Cancel, AutoSize = true, MinimumSize = new Size(88, 0), DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => Send();
        var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right };
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);
        grid.Controls.Add(buttons);
        grid.SetColumnSpan(buttons, 2);

        Controls.Add(grid);
        AcceptButton = ok;
        CancelButton = cancel;
        FormClosed += (_, _) => Empty();
        OpenDialogs.Track(this);
    }

    private static void AddRow(TableLayoutPanel grid, string label, TextBox box)
    {
        grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 6) });
        grid.Controls.Add(box);
    }

    private ResetRequest? request;

    private void Send()
    {
        var words = ResetRequest.Refusal(username.Text, password.Text, again.Text) ?? refuseNow();
        if (words is not null)
        {
            refusal.Text = words;
            return;
        }
        request = new ResetRequest(username.Text, password.Text);
        DialogResult = DialogResult.OK;
        Close();
    }

    private void Empty()
    {
        username.Text = "";
        password.Text = "";
        again.Text = "";
    }

    /// <summary>Asks; the request when the person pressed OK with boxes the dialog accepts, otherwise null.</summary>
    public static ResetRequest? Ask(string displayName, Func<string?> refuseNow)
    {
        using var dialog = new ResetDialog(displayName, refuseNow);
        return dialog.ShowDialog() == DialogResult.OK ? dialog.request : null;
    }
}
