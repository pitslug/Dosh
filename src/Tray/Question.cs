namespace Budgeting.Tray;

/// <summary>
/// A small question with a sentence and a row of buttons, drawn on top of everything (the tray has no window of its own).
/// </summary>
internal sealed class Question : Form
{
    private int chosen = -1;

    private Question(string title, string text, IReadOnlyList<string> buttons, int stayOpen, Action? onStayOpen)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 12) });

        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Anchor = AnchorStyles.Right };
        for (var i = 0; i < buttons.Count; i++)
        {
            var index = i;
            var button = new Button { Text = buttons[i], AutoSize = true, MinimumSize = new Size(88, 0) };
            button.Click += (_, _) =>
            {
                if (index == stayOpen)
                {
                    onStayOpen?.Invoke();
                    return;
                }
                chosen = index;
                Close();
            };
            row.Controls.Add(button);
            if (i == 0) AcceptButton = button;
        }
        layout.Controls.Add(row);
        Controls.Add(layout);
        OpenDialogs.Track(this);
    }

    /// <summary>
    /// Asks and returns the index of the button pressed, or -1 when the window was closed. The button at
    /// <paramref name="stayOpen"/> runs <paramref name="onStayOpen"/> and leaves the question open.
    /// </summary>
    public static int Ask(string title, string text, IReadOnlyList<string> buttons, int stayOpen = -1, Action? onStayOpen = null)
    {
        using var question = new Question(title, text, buttons, stayOpen, onStayOpen);
        question.ShowDialog();
        return question.chosen;
    }
}
