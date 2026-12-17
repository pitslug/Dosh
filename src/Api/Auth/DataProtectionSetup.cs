using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Auth;

/// <summary>
/// Keeps the data-protection keys (which sign session cookies and encrypt the stored client secret) in
/// <c>{DATA_DIR}/keys</c>, so sessions and the secret survive a restart of the container. If <c>DATA_DIR</c> does
/// not exist or cannot be written, as in tests or development, start-up carries on with the default key ring and
/// logs a warning; <see cref="KeyStorageStatus.KeysInDataDir"/> then reports false, which the no-lock-out rules check.
/// </summary>
public sealed class DataProtectionSetup(IOptions<AuthSettings> settings, ILoggerFactory loggerFactory, KeyStorageState state, IServiceProvider services)
    : IConfigureOptions<KeyManagementOptions>
{
    public const string ApplicationName = "budgeting";

    public void Configure(KeyManagementOptions options)
    {
        var dataDir = settings.Value.DataDir;
        var keysDirectory = TryPrepareKeysDirectory(dataDir, out var reason);
        state.KeysInDataDir = keysDirectory is not null;
        if (keysDirectory is null)
        {
            loggerFactory.CreateLogger<DataProtectionSetup>()
                .LogWarning("Sign-in keys are not being kept in DATA_DIR ({DataDir}): {Reason}. Sessions will not survive a restart.",
                    Logging.StartupSummary.PathForLog(dataDir, services.GetService<Logging.HostPlatform>() ?? Logging.HostPlatform.Current), reason);
            return;
        }
        var logger = loggerFactory.CreateLogger(Logging.AppEvents.SignInCategory);
        state.KeyFilesOwnerOnly = KeyFileModes.Tighten(keysDirectory, logger);
        options.XmlRepository = new OwnerOnlyXmlRepository(new FileSystemXmlRepository(keysDirectory, loggerFactory), keysDirectory, state, logger);
    }

    /// <summary>Returns the keys directory if it exists or could be created under an existing DATA_DIR, and is writable.</summary>
    private static DirectoryInfo? TryPrepareKeysDirectory(string dataDir, out string reason)
    {
        // DATA_DIR itself is never created here: it is a mounted volume in the container, and creating it
        // elsewhere (for example C:\config on a developer machine) would leave stray folders behind.
        if (!Directory.Exists(dataDir))
        {
            reason = "the directory does not exist";
            return null;
        }
        try
        {
            var keys = Directory.CreateDirectory(Path.Combine(dataDir, "keys"));
            var probe = Path.Combine(keys.FullName, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            reason = "";
            return keys;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            reason = "the directory cannot be written";
            return null;
        }
    }
}

/// <summary>
/// Makes the sign-in keys readable by the app's own user only (docs/SPEC.md 4.1d): on a system that is not Windows the keys
/// directory gets mode 0700 and every regular file directly in it 0600. Only regular files are touched: never a symbolic
/// link, a subdirectory, anything a link points to, or anything elsewhere in DATA_DIR. If a mode cannot be set, or a group
/// or other bit is still set afterwards, <c>KeysNotOwnerOnly</c> is logged; start-up carries on.
/// </summary>
public static class KeyFileModes
{
    public const string Yes = "yes";
    public const string No = "no";
    public const string NotChecked = "not checked";

    private const UnixFileMode GroupOrOther = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>Sets the modes and says whether everything is owner-only now: <see cref="Yes"/>, <see cref="No"/> or <see cref="NotChecked"/> on Windows.</summary>
    public static string Tighten(DirectoryInfo keys, ILogger logger, bool directoryToo = true)
    {
        if (OperatingSystem.IsWindows()) return NotChecked;
        var ownerOnly = true;
        try
        {
            if (directoryToo)
            {
                keys.UnixFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                keys.Refresh();
                ownerOnly &= (keys.UnixFileMode & GroupOrOther) == 0;
            }
            foreach (var file in keys.EnumerateFiles())
            {
                if (file.LinkTarget is not null || (file.Attributes & FileAttributes.ReparsePoint) != 0) continue; // a link: left alone
                file.UnixFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                file.Refresh();
                ownerOnly &= (file.UnixFileMode & GroupOrOther) == 0;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ownerOnly = false;
        }
        if (!ownerOnly) Logging.AppEvents.KeysNotOwnerOnly(logger, keys.FullName);
        return ownerOnly ? Yes : No;
    }
}

/// <summary>
/// The file key store, with every regular file in the keys directory set back to 0600 after each key it stores. The
/// directory's 0700 keeps others out in the moment before that; the file modes are a second fence.
/// </summary>
public sealed class OwnerOnlyXmlRepository(IXmlRepository inner, DirectoryInfo keys, KeyStorageState state, ILogger logger) : IXmlRepository
{
    public IReadOnlyCollection<System.Xml.Linq.XElement> GetAllElements() => inner.GetAllElements();

    public void StoreElement(System.Xml.Linq.XElement element, string friendlyName)
    {
        inner.StoreElement(element, friendlyName);
        var files = KeyFileModes.Tighten(keys, logger, directoryToo: false);
        if (state.KeyFilesOwnerOnly != KeyFileModes.No) state.KeyFilesOwnerOnly = files; // a directory found open stays reported

    }
}

/// <summary>Where the key storage decision is recorded. Written once, when the key options are first built.</summary>
public sealed class KeyStorageState
{
    private volatile bool _keysInDataDir;
    private volatile string _keyFilesOwnerOnly = "not checked";

    /// <summary>Whether the key files are readable by the app's own user only: <c>yes</c>, <c>no</c>, or <c>not checked</c> (Windows, or keys not kept).</summary>
    public string KeyFilesOwnerOnly
    {
        get => _keyFilesOwnerOnly;
        set => _keyFilesOwnerOnly = value;
    }

    public bool KeysInDataDir
    {
        get => _keysInDataDir;
        set => _keysInDataDir = value;
    }
}

/// <summary>Answers whether the signing keys are really being kept in DATA_DIR (not the temporary fallback).</summary>
public sealed class KeyStorageStatus(IOptions<KeyManagementOptions> keyOptions, KeyStorageState state)
{
    public bool KeysInDataDir
    {
        get
        {
            _ = keyOptions.Value; // make sure the storage decision has been taken
            return state.KeysInDataDir;
        }
    }
}
