using System.Text;

namespace Budgeting.Api.Auth;

/// <summary>What a username, display name and password may be.</summary>
public static class UsernameRules
{
    public const int MaxLength = 64;
    public const int MaxDisplayNameLength = 100;
    public const int MinPasswordLength = 10;

    /// <summary>Generous, so a pasted passphrase fits, but bounded so a huge body cannot be fed to the hasher.</summary>
    public const int MaxPasswordLength = 1024;

    public static string Normalise(string username) => username.Trim().ToUpperInvariant();

    private static bool IsAllowed(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '@';

    /// <summary>Returns an error message, or null when the username is acceptable.</summary>
    public static string? ValidateUsername(string? username)
    {
        var trimmed = username?.Trim() ?? "";
        if (trimmed.Length == 0) return "Enter a username.";
        if (trimmed.Length > MaxLength) return $"Use a username of at most {MaxLength} characters.";
        if (!trimmed.All(IsAllowed)) return "Use only letters, digits, full stops, hyphens, underscores and @ in a username.";
        return null;
    }

    public static string? ValidateDisplayName(string? displayName)
    {
        var trimmed = displayName?.Trim() ?? "";
        if (trimmed.Length == 0) return "Enter a name.";
        if (trimmed.Length > MaxDisplayNameLength) return $"Use a name of at most {MaxDisplayNameLength} characters.";
        // Postgres refuses NUL in text; no name needs a control character.
        if (trimmed.Any(char.IsControl)) return "Use a name without control characters such as tabs or line breaks.";
        return null;
    }

    /// <summary>
    /// What a password being set must be: long enough, and not one anyone would try first (<see cref="ObviousPasswords"/>).
    /// The names are the person's as they will be once the request is saved. Never asked at sign-in, where a password from
    /// before the rule still works, nor by the recovery file (<see cref="RecoveryFile"/>).
    /// </summary>
    public static string? ValidateNewPassword(string? password, string? username, string? displayName) =>
        ValidatePassword(password) ?? ObviousPasswords.Why(password!, username, displayName);

    /// <summary>The length alone. Everything but the recovery file asks <see cref="ValidateNewPassword"/>.</summary>
    public static string? ValidatePassword(string? password)
    {
        if (password is null || password.Length < MinPasswordLength) return $"Use a password of at least {MinPasswordLength} characters.";
        if (password.Length > MaxPasswordLength) return $"Use a password of at most {MaxPasswordLength} characters.";
        return null;
    }

    /// <summary>
    /// Turns a claim value into a username candidate by dropping characters a username may not contain.
    /// Used only to give an automatically created OIDC user a readable name; it is never used to find a user.
    /// </summary>
    public static string? Sanitise(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var builder = new StringBuilder();
        foreach (var c in value.Trim())
        {
            if (IsAllowed(c)) builder.Append(c);
            if (builder.Length == MaxLength - 6) break; // leave room for a "-n" suffix
        }
        return builder.Length == 0 ? null : builder.ToString();
    }
}
