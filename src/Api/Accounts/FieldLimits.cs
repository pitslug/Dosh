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

    /// <summary>Returns the value, or refuses it with a 400 naming the field and its limit.</summary>
    public static string? Check(string? value, int max, string field) =>
        value is not null && value.Length > max
            ? throw ApiProblem.BadInput($"{field} is too long: it can be at most {max} characters.")
            : value;
}
