using System.Text.RegularExpressions;

namespace Budgeting.Api.About;

/// <summary>
/// The Windows app's health proof (docs/SPEC.md 4.34 "Starting and stopping"): the tray gives each start a new value in
/// <see cref="Key"/>, and <c>/api/health</c> echoes it in <see cref="Header"/>, so the tray takes an answer as its own
/// server's only when it carries it, never another program's that holds the port while this one migrates. Echoed only on
/// the Windows app (<c>INSTALL_KIND=windows</c>) and only for a value of the tray's shape (32 lowercase hex characters);
/// a server never sends it.
/// </summary>
public sealed partial class HealthProof
{
    public const string Key = "HEALTH_PROOF";

    public const string Header = "X-Health-Proof";

    [GeneratedRegex("^[0-9a-f]{32}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Shape();

    private HealthProof(string? value) => Value = value;

    /// <summary>The value echoed, or null when nothing is.</summary>
    public string? Value { get; }

    public static HealthProof From(IConfiguration configuration, InstallSettings install) =>
        new(install.Kind == InstallKind.Windows && configuration[Key] is { } value && Shape().IsMatch(value) ? value : null);

    /// <summary>Adds the header to a health answer when there is a value to echo.</summary>
    public void Stamp(HttpResponse response)
    {
        if (Value is { } value) response.Headers[Header] = value;
    }
}
