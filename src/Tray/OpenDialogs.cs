namespace Budgeting.Tray;

/// <summary>
/// The tray's own questions that are open, so a quit (the menu's or the uninstall's event) closes them before the tray
/// stops, rather than leaving a modal loop running under an ended message loop.
/// </summary>
internal static class OpenDialogs
{
    private static readonly List<Form> Open = [];

    /// <summary>Tracks <paramref name="form"/> from when it is shown until it closes.</summary>
    public static void Track(Form form)
    {
        form.Shown += (_, _) => Open.Add(form);
        form.FormClosed += (_, _) => Open.Remove(form);
    }

    /// <summary>Closes every open question; each answers as closed (Cancel).</summary>
    public static void CloseAll()
    {
        foreach (var form in Open.ToList())
        {
            form.DialogResult = DialogResult.Cancel;
            form.Close();
        }
    }
}
