using System.Net.Http.Json;
using Budgeting.Api.Auth;

namespace Budgeting.Api.Tests.Auth;

/// <summary>A test of file modes: skipped on Windows, where the owner develops, so it first runs (and is first seen failing) on CI.</summary>
public sealed class UnixFactAttribute : FactAttribute
{
    public UnixFactAttribute()
    {
        if (OperatingSystem.IsWindows()) Skip = "File modes exist only on Unix-like systems. Runs in CI.";
    }
}

/// <summary>A test of Windows behaviour (DPAPI, file locking): skipped elsewhere. Its class name ends <c>WindowsOnlyTests</c> so the Windows job runs it.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Windows behaviour (DPAPI, file locking). Runs in the Windows job.";
    }
}

/// <summary>
/// The sign-in keys are readable by the app's own user only (docs/SPEC.md 4.1d): the keys directory is 0700 and every
/// regular file directly in it 0600, at start-up and after each new key. A symbolic link and what it points to are left alone.
/// </summary>
public class KeyFileModeTests
{
    private const UnixFileMode OwnerOnlyDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OpenFile = OwnerOnlyFile | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private static string KeysOf(AuthApp app) => Path.Combine(app.Host.Settings["DATA_DIR"]!, "keys");

    [UnixFact]
    public async Task The_keys_directory_and_its_files_are_owner_only_after_start_up_and_after_a_new_key_is_stored()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var app = AuthApp.Start();
        var keys = Directory.CreateDirectory(KeysOf(app));
        keys.UnixFileMode = OwnerOnlyDirectory | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        var old = Path.Combine(keys.FullName, "left-by-an-older-version.txt");
        await File.WriteAllTextAsync(old, "synthetic");
        File.SetUnixFileMode(old, OpenFile);

        var client = app.Client();
        await client.GetAsync("/api/auth/config");

        Assert.Equal(OwnerOnlyDirectory, new DirectoryInfo(keys.FullName).UnixFileMode);
        Assert.Equal(OwnerOnlyFile, File.GetUnixFileMode(old));
        Assert.Equal("yes", app.Service<KeyStorageState>().KeyFilesOwnerOnly);

        await AuthApp.SetUpAdminAsync(client); // the session cookie needs a key, so one is stored now

        var stored = Directory.GetFiles(keys.FullName, "*.xml");
        Assert.NotEmpty(stored);
        foreach (var file in stored) Assert.Equal(OwnerOnlyFile, File.GetUnixFileMode(file));
    }

    [UnixFact]
    public async Task A_symbolic_link_in_the_keys_directory_and_what_it_points_to_are_left_alone()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var app = AuthApp.Start();
        var keys = Directory.CreateDirectory(KeysOf(app));
        var outside = Path.Combine(app.Host.Settings["DATA_DIR"]!, "outside.txt");
        await File.WriteAllTextAsync(outside, "synthetic");
        File.SetUnixFileMode(outside, OpenFile);
        var link = Path.Combine(keys.FullName, "points-outside");
        File.CreateSymbolicLink(link, outside);

        await app.Client().PostAsJsonAsync("/api/auth/setup", new { username = "first.person", displayName = "First", password = "a-long-enough-password" });

        Assert.Equal(OpenFile, File.GetUnixFileMode(outside));
        Assert.NotNull(new FileInfo(link).LinkTarget);
    }
}
