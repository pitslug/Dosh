using Budgeting.Api.About;
using Budgeting.Api.Auth;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.SameAccount;

/// <summary>
/// The Windows app answers this Windows account's programs only (docs/SPEC.md 4.34 "This Windows account only"). A server
/// registers none of this, so it never asks Windows anything.
/// </summary>
public sealed class SameAccountFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        if (InstallSettings.Parse(configuration, out _) is not { Kind: InstallKind.Windows }) return;
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IPeers>(_ => OperatingSystem.IsWindows() ? new WindowsPeers() : new NoPeers());
        services.AddSingleton<SameAccountRule>();
        services.AddSingleton(sp => new RefusalPage(sp.GetRequiredService<IOptions<AuthSettings>>().Value.AppName, RefusalPage.Patience));
        services.AddSingleton(sp => new RefusalNotes(
            sp.GetRequiredService<ILoggerFactory>().CreateLogger(StartupSummary.Category), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IConfigureOptions<KestrelServerOptions>, SameAccountConnections>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api) { }

    /// <summary><c>INSTALL_KIND=windows</c> somewhere that is not Windows: nobody can be told, so nobody is answered.</summary>
    private sealed class NoPeers : IPeers
    {
        public string? OwnAccountSid => null;
        public int? ClientProcess(System.Net.IPEndPoint client, System.Net.IPEndPoint server) => null;
        public IPeerProgram? Open(int processId) => null;
    }
}

/// <summary>
/// Asks <see cref="SameAccountRule"/> once for each connection, on every address the web server listens on, before a byte of
/// it is read, and gives a refused one <see cref="RefusalPage"/>. Kestrel keeps one set of endpoint defaults, the last given: nothing else in the app
/// may call <c>ConfigureEndpointDefaults</c> (<c>SameAccountConnectionTests</c> goes through the real web server).
/// </summary>
public sealed class SameAccountConnections(SameAccountRule rule, RefusalNotes notes, RefusalPage page) : IConfigureOptions<KestrelServerOptions>
{
    public void Configure(KestrelServerOptions options) => options.ConfigureEndpointDefaults(endpoint => endpoint.Use(next => connection =>
    {
        if (rule.Accepts(connection.RemoteEndPoint, connection.LocalEndPoint)) return next(connection);
        notes.Refused();
        return page.GiveAsync(connection);
    }));
}
