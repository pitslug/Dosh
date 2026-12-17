using System.Xml.Linq;
using Budgeting.Api.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// On Windows the sign-in keys kept under DATA_DIR are also protected with DPAPI for the current user (docs/SPEC.md 4.33):
/// a key file holds an encrypted secret, never the plain master key.
/// </summary>
public class KeyProtectionWindowsOnlyTests
{
    [WindowsFact]
    public async Task A_key_file_under_DATA_DIR_holds_an_encrypted_secret_and_no_plain_master_key()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dataDir = Directory.CreateTempSubdirectory("auth-dpapi-").FullName;
        try
        {
            await using (var host = NewHost(("DATA_DIR", dataDir)))
            {
                var protectedText = host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Protect("a session");
                Assert.Equal("a session", host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Unprotect(protectedText));
                Assert.True(host.Services.GetRequiredService<KeyStorageStatus>().KeysInDataDir);
            }

            var files = Directory.GetFiles(Path.Combine(dataDir, "keys"), "*.xml");
            Assert.NotEmpty(files);
            foreach (var file in files)
            {
                var key = XDocument.Load(file);
                Assert.Contains(key.Descendants(), e => e.Name.LocalName == "encryptedSecret");
                Assert.DoesNotContain(key.Descendants(), e => e.Name.LocalName == "masterKey");
            }
        }
        finally
        {
            Directory.Delete(dataDir, recursive: true);
        }
    }
}
