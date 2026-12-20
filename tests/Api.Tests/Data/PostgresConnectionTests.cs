using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Budgeting.Api.Tests.Data;

/// <summary>
/// Npgsql 10 tries Kerberos encryption first unless told not to, and where the image has no Kerberos library a raw line
/// about it reaches the container's log past the app's own formatters (docs/SPEC.md 6.1).
/// </summary>
public class PostgresConnectionTests
{
    [Fact]
    public void The_app_never_tries_kerberos_encryption()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DatabaseSetup.Configure(options, new ConfigurationBuilder().Build());
        using var db = new AppDbContext(options.Options);

        Assert.Equal(GssEncryptionMode.Disable, new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString()).GssEncryptionMode);
    }
}
