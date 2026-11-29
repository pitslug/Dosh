using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;

namespace Budgeting.Api.Auth;

/// <summary>
/// Keeps the data-protection keys (which sign session cookies) in <c>{DATA_DIR}/keys</c>, so sessions survive a
/// restart of the container. If <c>DATA_DIR</c> does not exist or cannot be written, as in tests or development,
/// start-up carries on with the default key ring and logs a warning.
/// </summary>
public static class DataProtectionSetup
{
    public const string ApplicationName = "budgeting";

    public static void Configure(KeyManagementOptions options, AuthSettings settings, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger(typeof(DataProtectionSetup));
        var keysDirectory = TryPrepareKeysDirectory(settings.DataDir, out var reason);
        if (keysDirectory is null)
        {
            logger.LogWarning("Sign-in keys are not being kept in DATA_DIR ({DataDir}): {Reason}. Sessions will not survive a restart.", settings.DataDir, reason);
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
