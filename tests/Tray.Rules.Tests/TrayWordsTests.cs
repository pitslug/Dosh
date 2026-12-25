using System.Text.RegularExpressions;

namespace Budgeting.Tray.Rules.Tests;

public class TrayWordsTests
{
    private const string DisplayName = "Dosh";

    // docs/SPEC.md 4.34 and 4.35, read from the repository, so a change to the spec's words fails here until the tray's
    // words follow.
    private static readonly Lazy<string> SpecSection = new(() =>
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var spec = File.ReadAllText(Path.Combine(dir.FullName, "docs", "SPEC.md"));
        var start = spec.IndexOf("### 4.34 ", StringComparison.Ordinal);
        var end = spec.IndexOf("### 4.36 ", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "SPEC.md has no 4.34 to 4.35.");
        return spec[start..end];
    });

    // Each sentence with its {0} filled as the spec writes it: <n> for the port, <name> for a username, the display name
    // as "Dosh".
    public static TheoryData<string, string> Sentences() => new()
    {
        { nameof(TrayWords.PortTaken), string.Format(TrayWords.PortTaken, "<n>") },
        { nameof(TrayWords.Upgrading), TrayWords.Upgrading },
        { nameof(TrayWords.UpgradingQuit), string.Format(TrayWords.UpgradingQuit, DisplayName) },
        { nameof(TrayWords.StartingQuit), string.Format(TrayWords.StartingQuit, DisplayName) },
        { nameof(TrayWords.NoFreePort), string.Format(TrayWords.NoFreePort, Ports.First, Ports.Last) },
        { nameof(TrayWords.Stopped), string.Format(TrayWords.Stopped, DisplayName) },
        { nameof(TrayWords.BackupAsk), TrayWords.BackupAsk },
        { nameof(TrayWords.BackupAskDefault), string.Format(TrayWords.BackupAskDefault, InstallIds.DefaultBackupFolderShown) },
        { nameof(TrayWords.BackupNotSet), TrayWords.BackupNotSet },
        { nameof(TrayWords.LastBackupFailed), TrayWords.LastBackupFailed },
        { nameof(TrayWords.PortHeldElsewhere), string.Format(TrayWords.PortHeldElsewhere, DisplayName) },
        { nameof(TrayWords.UpdateReady), string.Format(TrayWords.UpdateReady, DisplayName) },
        { nameof(TrayWords.UpdateFailed), string.Format(TrayWords.UpdateFailed, DisplayName) },
        { nameof(TrayWords.ResetDone), TrayWords.ResetDone },
        { nameof(TrayWords.ResetUnknownUser), string.Format(TrayWords.ResetUnknownUser, "<name>") },
        { nameof(TrayWords.ResetDoneTurnedOff), string.Format(TrayWords.ResetDoneTurnedOff, "<name>") },
        { nameof(TrayWords.ResetDonePasswordOff), TrayWords.ResetDonePasswordOff },
        { nameof(TrayWords.CouldNotStart), string.Format(TrayWords.CouldNotStart, DisplayName) },
        { nameof(TrayWords.ResetFailed), TrayWords.ResetFailed },
        { nameof(TrayWords.ResetTurnsOffTwoStep), TrayWords.ResetTurnsOffTwoStep },
        { nameof(TrayWords.ResetEmpty), TrayWords.ResetEmpty },
        { nameof(TrayWords.ResetLineBreak), TrayWords.ResetLineBreak },
        { nameof(TrayWords.ResetDiffer), TrayWords.ResetDiffer },
        { nameof(TrayWords.RestartedNotice), string.Format(TrayWords.RestartedNotice, DisplayName) },
        { nameof(TrayWords.BackupFailedNotice), TrayWords.BackupFailedNotice },
        { nameof(TrayWords.UpToDate), string.Format(TrayWords.UpToDate, DisplayName) },
        { nameof(TrayWords.CheckFailed), TrayWords.CheckFailed },
        { nameof(TrayWords.Busy), string.Format(TrayWords.Busy, DisplayName) },
        { nameof(TrayWords.NameHeldElsewhere), string.Format(TrayWords.NameHeldElsewhere, DisplayName) },
    };

    [Theory]
    [MemberData(nameof(Sentences))]
    public void Each_sentence_is_the_specs_own_in_quotes(string name, string filled)
    {
        Assert.True(SpecSection.Value.Contains("\"" + filled + "\"", StringComparison.Ordinal),
            name + " is not in SPEC 4.34 or 4.35 as written: " + filled);
    }

    public static TheoryData<string, string> Labels() => new()
    {
        { nameof(TrayWords.Open), TrayWords.Open },
        { nameof(TrayWords.More), TrayWords.More },
        { nameof(TrayWords.CheckForUpdates), TrayWords.CheckForUpdates },
        { nameof(TrayWords.BackupFolder), TrayWords.BackupFolder },
        { nameof(TrayWords.ResetPassword), TrayWords.ResetPassword },
        { nameof(TrayWords.OpenLogsFolder), TrayWords.OpenLogsFolder },
        { nameof(TrayWords.RestartToUpdate), TrayWords.RestartToUpdate },
        { nameof(TrayWords.Quit), TrayWords.Quit },
        { nameof(TrayWords.Retry), TrayWords.Retry },
        { nameof(TrayWords.UseAnotherPort), TrayWords.UseAnotherPort },
        { nameof(TrayWords.StartAgain), TrayWords.StartAgain },
        { nameof(TrayWords.ChooseFolder), TrayWords.ChooseFolder },
        { nameof(TrayWords.UseThisFolder), TrayWords.UseThisFolder },
        { nameof(TrayWords.ChooseAnother), TrayWords.ChooseAnother },
        { nameof(TrayWords.NotNow), TrayWords.NotNow },
        { nameof(TrayWords.ResetUsername), TrayWords.ResetUsername },
        { nameof(TrayWords.ResetNewPassword), TrayWords.ResetNewPassword },
        { nameof(TrayWords.ResetNewPasswordAgain), TrayWords.ResetNewPasswordAgain },
        { nameof(TrayWords.ResetConfirm), TrayWords.ResetConfirm },
        { nameof(TrayWords.Cancel), TrayWords.Cancel },
    };

    [Theory]
    [MemberData(nameof(Labels))]
    public void Each_label_is_a_whole_item_of_the_specs_menu_or_a_questions_buttons(string name, string label)
    {
        // A label is an item of a list: after the menu's heading, a comma, a colon, "with" or "and", and before a comma, a
        // bracket, "and" or a full stop. So a short label (Open, Quit) is never found as part of other words.
        var before = "(?:" + Regex.Escape("**Menu.** ") + "|, |with | and |: )";
        var after = "(?=, | [(]| and |[.])";
        Assert.True(Regex.IsMatch(SpecSection.Value, before + Regex.Escape(label) + after),
            name + " is not an item of SPEC 4.34's menu or a question's buttons: " + label);
    }

    [Fact]
    public void The_menu_lists_the_specs_entries_in_its_order()
    {
        // Owner, 18 December 2026: Open and Quit at the top, what is needed now beside them, the rest under More.
        var top = string.Join(", ", TrayWords.Open + " (the default, also a double-click)",
            TrayWords.RestartToUpdate + " (only while an update is ready, 4.35)", TrayWords.More, TrayWords.Quit);
        var more = string.Join(", ", TrayWords.CheckForUpdates + " (only while update checks are on, 4.35)",
            TrayWords.ResetPassword, TrayWords.BackupFolder, TrayWords.OpenLogsFolder);
        Assert.Contains("**Menu.** " + top + ". " + TrayWords.More + " is a submenu with " + more + ".", SpecSection.Value);
    }

    [Fact]
    public void The_stopped_tooltip_fits_with_the_longest_display_name()
    {
        // NotifyIcon.Text throws above 127 characters, and the stopped words are the longest it shows.
        var longest = new string('a', AppName.MaxLength);
        Assert.True(string.Format(TrayWords.Stopped, longest).Length <= 127);
        Assert.True(string.Format(TrayWords.Upgrading, longest).Length <= 127);
    }

    [Fact]
    public void The_display_name_is_never_written_into_the_words()
    {
        foreach (var field in typeof(TrayWords).GetFields())
            Assert.DoesNotContain(DisplayName, (string)field.GetValue(null)!);
    }

    [Fact]
    public void The_words_the_owner_confirmed_on_19_December_2026_are_these()
    {
        // Owner, 19 December 2026: every tray sentence proposed while building is confirmed, three of them changed.
        Assert.Equal("{0} is already running for another Windows account on this PC. Sign out of that account, then try again.", TrayWords.NameHeldElsewhere);
        Assert.Equal("A username or password can't contain a line break.", TrayWords.ResetLineBreak);
        Assert.Equal("Reset password", TrayWords.ResetConfirm);
        Assert.DoesNotContain("for the owner to confirm", SpecSection.Value);
    }
}
