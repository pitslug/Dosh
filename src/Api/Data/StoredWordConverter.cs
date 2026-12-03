using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Budgeting.Api.Data;

/// <summary>
/// Stores an enum as its word, as <c>HasConversion&lt;string&gt;()</c> does, but reads text it does not know (a word a later
/// version wrote, such as a <c>Needs</c> kind of <c>Yearly</c>) as <see cref="Unknown"/>, a value outside the enum, instead of
/// throwing or falling back to a real choice. A known word, and a number stored before choices had to be words, read exactly
/// as before. <c>StoredShapes</c> then leaves such a row out of every read (docs/SPEC.md 4.9).
/// </summary>
public sealed class StoredWordConverter<TEnum>() : ValueConverter<TEnum, string>(v => v.ToString(), s => Read(s)) where TEnum : struct, Enum
{
    /// <summary>What unknown text reads as: -1, outside every enum the app stores.</summary>
    public static TEnum Unknown => (TEnum)Enum.ToObject(typeof(TEnum), -1);

    /// <summary>The stored text as the enum: its word or number, matched as the framework's own conversion matches it, or <see cref="Unknown"/>.</summary>
    public static TEnum Read(string stored) => Enum.TryParse<TEnum>(stored, out var value) ? value : Unknown;
}
