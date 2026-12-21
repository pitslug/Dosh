namespace Budgeting.Api.Infrastructure;

/// <summary>The one cut for text kept to a length (bank feed and bank file rows, bank account names, imported names and memos).</summary>
public static class TextCut
{
    /// <summary>
    /// <paramref name="text"/> as it is when it fits, otherwise at most <paramref name="max"/> characters with the end's white
    /// space trimmed, never ending half way through a surrogate pair (a character outside the Basic Multilingual Plane, such as
    /// an emoji, is two chars: a cut between them would store text no database or JSON writer accepts as it is).
    /// </summary>
    public static string Within(string text, int max)
    {
        if (text.Length <= max) return text;
        var length = max > 0 && char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
        return text[..length].TrimEnd();
    }
}
