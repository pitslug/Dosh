using Budgeting.Api.Logging;

namespace Budgeting.Api.About;

/// <summary>What kind of install this is (docs/SPEC.md 4.36): a server (Docker or otherwise) or the Windows app.</summary>
public enum InstallKind { Server, Windows }

/// <summary>
/// The install settings (docs/SPEC.md 4.36 and 6): <see cref="KindKey"/> (<c>server</c>, the default, or <c>windows</c>),
/// <see cref="UpdateCheckKey"/> (<c>on</c>, the default, or <c>off</c>) and <see cref="RepositoryKey"/> (<c>owner/name</c>,
/// default <see cref="DefaultRepository"/>). Read once at start-up (<see cref="InstallStartup"/>); an unset or empty value
/// takes the default, words are read with case and spaces ignored, and anything else stops start-up with a fixed Error
/// event naming the setting, never the value, written before the throw.
/// </summary>
public sealed record InstallSettings(InstallKind Kind, bool UpdateCheckOn, string Repository)
{
    public const string KindKey = "INSTALL_KIND";
    public const string UpdateCheckKey = "UPDATE_CHECK";
    public const string RepositoryKey = "UPDATE_REPOSITORY";
    public const string DefaultRepository = "pitslug/Dosh";

    /// <summary>Whether this install asks GitHub for the newest release: only a server with the check on.</summary>
    public bool ChecksForUpdates => Kind == InstallKind.Server && UpdateCheckOn;

    /// <summary>The kind as the version read and the start-up line say it.</summary>
    public string KindWord => Kind == InstallKind.Windows ? "windows" : "server";

    /// <summary>Reads the three settings, stopping start-up on a bad one.</summary>
    public static InstallSettings Read(IConfiguration configuration, ILogger logger)
    {
        if (Parse(configuration, out var bad) is { } settings) return settings;
        switch (bad)
        {
            case KindKey: AppEvents.InstallKindInvalid(logger); break;
            case UpdateCheckKey: AppEvents.UpdateCheckSettingInvalid(logger); break;
            default: AppEvents.UpdateRepositoryInvalid(logger); break;
        }
        throw new InvalidOperationException(bad + " has a value outside its listed words.");
    }

    /// <summary>The settings, or null with the first bad setting's key. Logs nothing: registration reads it too.</summary>
    public static InstallSettings? Parse(IConfiguration configuration, out string? badKey)
    {
        badKey = null;
        InstallKind? kind = Word(configuration[KindKey]) switch
        {
            null or "server" => InstallKind.Server,
            "windows" => InstallKind.Windows,
            _ => null,
        };
        if (kind is null) { badKey = KindKey; return null; }

        bool? on = Word(configuration[UpdateCheckKey]) switch
        {
            null or "on" => true,
            "off" => false,
            _ => null,
        };
        if (on is null) { badKey = UpdateCheckKey; return null; }

        var repository = string.IsNullOrWhiteSpace(configuration[RepositoryKey]) ? DefaultRepository : configuration[RepositoryKey]!.Trim();
        if (!IsRepository(repository)) { badKey = RepositoryKey; return null; }

        return new InstallSettings(kind.Value, on.Value, repository);
    }

    private static string? Word(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    /// <summary><c>owner/name</c>: an owner of ASCII letters, digits and hyphens; a name of those, dots and underscores; neither <c>.</c> nor <c>..</c>.</summary>
    private static bool IsRepository(string value)
    {
        var parts = value.Split('/');
        return parts.Length == 2 && !parts.Any(p => p is "." or "..")
            && parts[0].Length > 0 && parts[0].All(c => IsAsciiLetterOrDigit(c) || c == '-')
            && parts[1].Length > 0 && parts[1].All(c => IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_');
    }

    private static bool IsAsciiLetterOrDigit(char c) => c is >= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z';
}

/// <summary>Reads the install settings when the host starts, so a bad value stops start-up rather than the first request.</summary>
public sealed class InstallStartup(IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = services.GetRequiredService<InstallSettings>();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
