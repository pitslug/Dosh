using Budgeting.Api.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace Budgeting.Api.Tests.Infrastructure;

/// <summary>
/// Only the app's own settings are read from <c>NAME_FILE</c> (security review of 21 December 2026): another program's
/// <c>*_FILE</c> variable, such as <c>SSL_CERT_FILE</c>, is neither read as a secret nor allowed to stop start-up.
/// </summary>
public class SecretFilesTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"secret-files-{Guid.NewGuid():N}.txt");

    public void Dispose() => File.Delete(_file);

    private static IConfiguration Read(System.Collections.Hashtable environment) =>
        new ConfigurationBuilder().AddSecretFiles(environment).Build();

    [Fact]
    public void An_apps_own_setting_is_read_from_its_file()
    {
        File.WriteAllText(_file, " invented-password \n");
        Assert.Equal("invented-password", Read(new() { ["DB_PASSWORD_FILE"] = _file })["DB_PASSWORD"]);
    }

    [Fact]
    public void Another_programs_file_variable_is_left_alone_even_when_its_file_does_not_exist()
    {
        File.WriteAllText(_file, "not a setting");
        var missing = Path.Combine(Path.GetTempPath(), $"no-such-{Guid.NewGuid():N}.pem");

        var configuration = Read(new() { ["SSL_CERT_FILE"] = missing, ["SOMETHING_ELSE_FILE"] = _file });

        Assert.Null(configuration["SSL_CERT"]);
        Assert.Null(configuration["SOMETHING_ELSE"]);
    }

    [Fact]
    public void Every_setting_the_app_names_can_be_given_as_a_file()
    {
        // The settings docs/SPEC.md 6 and 6.1 list (TZ is read by the runtime, not the app; the two recovery files are paths).
        foreach (var name in new[] { "APP_NAME", "DB_HOST", "DB_PORT", "DB_NAME", "DB_USER", "DB_PASSWORD", "AUTH_PASSWORD_ENABLED", "OIDC_ISSUER",
                     "OIDC_CLIENT_ID", "OIDC_CLIENT_SECRET", "OIDC_SCOPES", "OIDC_LABEL", "OIDC_AUTO_CREATE", "TRUSTED_PROXIES", "DATA_DIR", "DB_SNAPSHOT",
                     "DB_PROVIDER", "DB_SQLITE", "UPDATE_CHECK", "UPDATE_REPOSITORY", "INSTALL_KIND", "UPDATE_INSTALL_EVENT", "STOP_WHEN_STDIN_CLOSES",
                     "LOG_LEVEL", "LOG_FORMAT" })
        {
            File.WriteAllText(_file, "value of " + name);
            Assert.Equal("value of " + name, Read(new() { [name + "_FILE"] = _file })[name]);
        }
    }
}
