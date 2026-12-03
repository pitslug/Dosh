using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Budgeting.Api.Data;

/// <summary>
/// Stores an enum as its word, as <c>HasConversion&lt;string&gt;()</c> does, and reads a word in any case and a number
/// stored before choices had to be words as the framework's own conversion reads them. Text it does not know (a word a later
/// version wrote, such as a <c>Needs</c> kind of <c>Yearly</c>) and a list of words (a flags OR, never a value stored here)
/// read as <see cref="Unknown"/>, a value outside the enum, where the framework would fall back to the first choice.
/// <c>StoredShapes</c> then leaves such a row out of every read (docs/SPEC.md 4.9).
/// </summary>
public sealed class StoredWordConverter<TEnum>() : ValueConverter<TEnum, string>(v => v.ToString(), s => Read(s)) where TEnum : struct, Enum
{
    /// <summary>What unknown text reads as: -1, outside every enum the app stores.</summary>
    public static TEnum Unknown => (TEnum)Enum.ToObject(typeof(TEnum), -1);

    /// <summary>The stored text as the enum: one word in any case, or a number, else <see cref="Unknown"/>.</summary>
    public static TEnum Read(string stored) =>
        !stored.Contains(',', StringComparison.Ordinal) && Enum.TryParse<TEnum>(stored, ignoreCase: true, out var value) ? value : Unknown;
}
