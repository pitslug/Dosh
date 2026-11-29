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
public sealed class DataProtectionSetup(IOptions<AuthSettings> settings, ILoggerFactory loggerFactory, KeyStorageState state)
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
                .LogWarning("Sign-in keys are not being kept in DATA_DIR ({DataDir}): {Reason}. Sessions will not survive a restart.", dataDir, reason);
            return;
        }
        options.XmlRepository = new FileSystemXmlRepository(keysDirectory, loggerFactory);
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

/// <summary>Where the key storage decision is recorded. Written once, when the key options are first built.</summary>
public sealed class KeyStorageState
{
    private volatile bool _keysInDataDir;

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
