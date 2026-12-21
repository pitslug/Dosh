namespace Budgeting.Tray.Rules.Tests;

public class InstallIdsTests
{
    [Fact]
    public void The_names_that_locate_an_install_are_the_specs_fixed_words()
    {
        Assert.Equal("Dosh", InstallIds.PackageId);
        Assert.Equal("DoshData", InstallIds.DataFolderName);
        Assert.Equal("Dosh", InstallIds.RunEntryName);
        Assert.Equal("Dosh-backup-", InstallIds.BackupPrefix);
        Assert.Equal("Dosh Backups", InstallIds.DefaultBackupFolderName);
        Assert.Equal(@"Documents\Dosh Backups", InstallIds.DefaultBackupFolderShown);
    }

    [Fact]
    public void The_quit_event_is_global_and_named_for_the_account()
    {
        // Global: an uninstall in another session of the same account reaches the tray (docs/SPEC.md 4.35).
        Assert.Equal("Global\\Dosh-quit-S-1-5-21-1000", InstallIds.QuitEventName("S-1-5-21-1000"));
    }

    [Fact]
    public void The_mutex_the_tray_used_before_its_lock_file_is_still_recognised()
    {
        // 1.3.1 and before held one tray per account by this name; a newer tray treats a live one as a tray running.
        Assert.Equal("Global\\Dosh-S-1-5-21-1000", InstallIds.LegacyMutexName("S-1-5-21-1000"));
        Assert.Throws<ArgumentException>(() => InstallIds.LegacyMutexName("S-1"));
    }

    [Fact]
    public void The_open_event_is_global_and_named_for_the_account()
    {
        Assert.Equal("Global\\Dosh-open-S-1-5-21-1000", InstallIds.OpenEventName("S-1-5-21-1000"));
    }

    [Fact]
    public void The_update_event_is_local_and_named_for_the_account()
    {
        Assert.Equal("Local\\Dosh-update-S-1-5-21-1000", InstallIds.UpdateEventName("S-1-5-21-1000"));
    }

    [Fact]
    public void The_update_answered_event_is_local_and_named_for_the_account()
    {
        Assert.Equal("Local\\Dosh-update-answered-S-1-5-21-1000", InstallIds.UpdateAnsweredEventName("S-1-5-21-1000"));
        Assert.Throws<ArgumentException>(() => InstallIds.UpdateAnsweredEventName("S-1"));
    }

    [Fact]
    public void The_update_check_event_is_local_and_named_for_the_account()
    {
        Assert.Equal("Local\\Dosh-update-check-S-1-5-21-1000", InstallIds.UpdateCheckEventName("S-1-5-21-1000"));
        Assert.Throws<ArgumentException>(() => InstallIds.UpdateCheckEventName(""));
    }

    [Fact]
    public void A_name_needs_an_account()
    {
        Assert.Throws<ArgumentException>(() => InstallIds.OpenEventName(""));
        Assert.Throws<ArgumentException>(() => InstallIds.QuitEventName(""));
        Assert.Throws<ArgumentException>(() => InstallIds.UpdateEventName(""));
    }

    [Theory]
    [InlineData("S-1-5-21-1000\\x")]
    [InlineData("S-1-5-21-1000\\")]
    [InlineData("S-1")]
    [InlineData("S-2-5-21")]
    [InlineData("s-1-5-21")]
    [InlineData("S-1-5--21")]
    [InlineData("S-1-5-21-")]
    [InlineData("S-1-5-21-1000\n")]
    [InlineData("S-1-5-x")]
    [InlineData("Global")]
    public void A_sid_of_any_other_shape_is_refused(string sid)
    {
        Assert.Throws<ArgumentException>(() => InstallIds.OpenEventName(sid));
        Assert.Throws<ArgumentException>(() => InstallIds.QuitEventName(sid));
        Assert.Throws<ArgumentException>(() => InstallIds.UpdateEventName(sid));
    }

    [Theory]
    [InlineData("S-1-5-18")]
    [InlineData("S-1-5-21-3623811015-3361044348-30300820-1013")]
    public void A_sid_of_the_right_shape_is_accepted(string sid)
    {
        Assert.EndsWith("-" + sid, InstallIds.OpenEventName(sid));
    }

    [Fact]
    public void The_data_folder_sits_in_local_app_data_under_its_fixed_name()
    {
        var local = Path.Combine(Path.GetTempPath(), "local");
        Assert.Equal(Path.Combine(local, "DoshData"), InstallIds.DataFolder(local));
    }

    [Fact]
    public void Written_names_hold_real_backslashes_and_no_control_characters()
    {
        var name = InstallIds.OpenEventName("S-1-5-18");
        Assert.Equal(6, name.IndexOf('\\'));
        Assert.DoesNotContain(name, char.IsControl);
    }
}
