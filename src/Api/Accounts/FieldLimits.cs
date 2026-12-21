using System.Text;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.Accounts;

/// <summary>
/// The longest text each column holds. Checked before saving so a too-long value is a clear 400 on every
/// database (sqlite ignores lengths; Postgres would refuse the row). These must equal the HasMaxLength values
/// in the entity configurations; a test compares them with the model.
/// </summary>
public static class FieldLimits
{
    public const int Name = 200;
    public const int Memo = 1000;
    public const int ImportId = 300;

    /// <summary>An id from the source of an import (SPEC 4.11 allows 1 to 100 characters).</summary>
    public const int ExternalId = 100;

    /// <summary>
    /// Returns the value as it is stored, cleaned of control characters (<see cref="Clean"/>), or refuses it with a 400 naming the
    /// field and its limit. A caller that stores the text stores what this returns.
    /// </summary>
    public static string? Check(string? value, int max, string field)
    {
        var cleaned = Clean(value);
        return cleaned is not null && cleaned.Length > max
            ? throw ApiProblem.BadInput($"{field} is too long: it can be at most {max} characters.")
            : cleaned;
    }

    /// <summary>A required name as it is stored (<see cref="Check"/>): refused when nothing is left of it.</summary>
    public static string RequireName(string? name, string field = "name")
    {
        var cleaned = Check(name?.Trim(), Name, field);
        return string.IsNullOrWhiteSpace(cleaned) ? throw ApiProblem.BadInput("A name is required.") : cleaned;
    }

    /// <summary>
    /// Typed text as it is stored: every control character (a tab, a line break, NUL, which Postgres refuses in text and sqlite
    /// keeps) becomes a space, and the ends are trimmed again when anything changed. Null stays null; text with none is
    /// returned as it is.
    /// </summary>
    public static string? Clean(string? value)
    {
        if (value is null || !value.Any(char.IsControl)) return value;
        var builder = new StringBuilder(value.Length);
        foreach (var c in value) builder.Append(char.IsControl(c) ? ' ' : c);
        return builder.ToString().Trim();
    }
}
