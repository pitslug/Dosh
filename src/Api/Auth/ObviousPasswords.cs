namespace Budgeting.Api.Auth;

/// <summary>
/// Refuses a password anyone would try first (docs/SPEC.md 4.1): guessing is limited by address, never by person, so many
/// addresses could work through the obvious ones. A small rule and a short list, never a full check: a doubtful password is
/// let through. Asked only where a password is set (<see cref="UsernameRules.ValidateNewPassword"/>), never at sign-in.
/// The web client's fixtures hold the one copy (<c>obviousPassword.ts</c>); both answer <c>obviousPasswords.cases.json</c>.
/// </summary>
public static class ObviousPasswords
{
    public const string Name = "This password is too easy to guess: it is little more than the username or name.";
    public const string Repeat = "This password is too easy to guess: it repeats one or two characters.";
    public const string Run = "This password is too easy to guess: it runs along the keyboard, the alphabet or the numbers.";
    public const string Word = "This password is too easy to guess: it is a well-known word with little added.";

    /// <summary>A name shorter than this is not looked for: it would be found by chance.</summary>
    private const int ShortestName = 3;

    /// <summary>With the names and known words taken out, this many letters left make a password more than the name.</summary>
    private const int LettersBesideAName = 4;

    /// <summary>This many characters in order are a run.</summary>
    private const int ShortestRun = 3;

    /// <summary>This many characters beside the runs still leave nothing but runs ("12345678910").</summary>
    private const int CharactersBesideRuns = 2;

    /// <summary>Three known words together are a phrase, and let through.</summary>
    private const int MostKnownWords = 2;

    /// <summary>This many letters left beside a known word are still little added ("password1a").</summary>
    private const int LettersBesideAWord = 1;

    /// <summary>More than this many characters beside the names, words, runs and years, one typed again and again counted once, make a password too long to guess that way.</summary>
    private const int MostAdded = 8;

    /// <summary>The alphabet, the numbers, the keyboard's rows, its slanting columns, its rows taken in turn, the number pad's columns, and the numbers in pairs; each is read both ways.</summary>
    private static readonly string[] Runs =
    [
        "abcdefghijklmnopqrstuvwxyz", "01234567890", "qwertyuiop", "asdfghjkl", "zxcvbnm",
        "1qaz", "2wsx", "3edc", "4rfv", "5tgb", "6yhn", "7ujm", "1q2w3e4r5t6y7u8i9o0p",
        "q1w2e3r4t5y6u7i8o9p0", "147", "258", "369", "11223344556677889900",
    ];

    /// <summary>Longest first, so a word inside another is not counted twice.</summary>
    private static readonly string[] Words = new[]
    {
        "password", "passcode", "passphrase", "pass", "qwerty", "qwertz", "azerty", "letmein", "welcome", "changeme", "default",
        "admin", "administrator", "login", "master", "secret", "private", "guest", "user", "test", "testing", "temp", "temporary",
        "iloveyou", "sunshine", "princess", "dragon", "monkey", "football", "cricket", "baseball", "superman", "batman", "starwars",
        "shadow", "hello", "whatever", "trustno", "computer", "internet", "money", "budget", "banking", "finance", "australia", "sydney",
        "melbourne", "brisbane", "summer", "autumn", "winter", "spring", "monday", "tuesday", "wednesday", "thursday", "friday",
        "saturday", "sunday", "january", "february", "march", "april", "june", "july", "august", "september", "october", "november",
        "december",
    }.OrderByDescending(w => w.Length).ToArray();

    /// <summary>Why this password is refused as obvious, in one sentence, or null when it is not. The names are the person's own.</summary>
    public static string? Why(string password, string? username, string? displayName)
    {
        var text = string.Concat(password.Select(char.ToLowerInvariant));
        if (text.Distinct().Count() <= 2) return Repeat;
        if (IsAllRuns(text)) return Run;

        // A 1 may stand for an i or an l, so both readings are tried.
        var names = NamesIn(username).Concat(NamesIn(displayName)).Distinct().OrderByDescending(n => n.Length).ToArray();
        var expected = RunsIn(text);
        MarkYears(text, expected);
        foreach (var one in "il")
        {
            var folded = Fold(text, one);
            var taken = new bool[text.Length];
            var named = names.Count(n => Take(folded, Fold(n, one), taken)) > 0;
            var known = Words.Count(w => Take(folded, w, taken));
            if (text.Where((c, i) => !taken[i] && !expected[i] && !char.IsWhiteSpace(c) && (i == 0 || text[i - 1] != c)).Count() > MostAdded) continue;
            var left = text.Where((c, i) => !taken[i] && char.IsLetter(c)).Count();
            if (named && left < LettersBesideAName) return Name;
            if (known is > 0 and <= MostKnownWords && left <= LettersBesideAWord) return Word;
        }
        return null;
    }

    /// <summary>A name whole, without its spaces and marks, and each of its parts, the short ones left out.</summary>
    private static IEnumerable<string> NamesIn(string? name)
    {
        var plain = string.Concat((name ?? "").Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' '));
        return plain.Split(' ', StringSplitOptions.RemoveEmptyEntries).Append(plain.Replace(" ", "", StringComparison.Ordinal)).Where(n => n.Length >= ShortestName);
    }

    /// <summary>Lookalike characters read as the letters they stand for, one for one, so places in the text stay the same.</summary>
    private static string Fold(string text, char one) => string.Concat(text.Select(c => c switch
    {
        '0' => 'o',
        '1' => one,
        '3' => 'e',
        '4' or '@' => 'a',
        '5' or '$' => 's',
        '7' => 't',
        '!' => 'i',
        _ => c,
    }));

    /// <summary>Marks every place <paramref name="word"/> stands in <paramref name="text"/>; false when it stands nowhere not already marked.</summary>
    private static bool Take(string text, string word, bool[] taken)
    {
        var found = false;
        for (var at = text.IndexOf(word, StringComparison.Ordinal); at >= 0; at = text.IndexOf(word, at + word.Length, StringComparison.Ordinal))
        {
            var place = taken.AsSpan(at, word.Length);
            if (!place.Contains(false)) continue;
            place.Fill(true);
            found = true;
            if (at + word.Length >= text.Length) break;
        }
        return found;
    }

    /// <summary>True when the letters and digits, with everything between them left out, are runs and at most <see cref="CharactersBesideRuns"/> more.</summary>
    private static bool IsAllRuns(string text)
    {
        var plain = string.Concat(text.Where(char.IsLetterOrDigit));
        var beside = RunsIn(plain).Count(inRun => !inRun);
        return beside <= CharactersBesideRuns && plain.Length > beside;
    }

    /// <summary>Which characters are part of a run.</summary>
    private static bool[] RunsIn(string text)
    {
        var marked = new bool[text.Length];
        for (var at = 0; at < text.Length;)
        {
            var length = LongestRunAt(text, at);
            if (length >= ShortestRun) marked.AsSpan(at, length).Fill(true);
            at += length >= ShortestRun ? length : 1;
        }
        return marked;
    }

    /// <summary>Marks each year from 1900 to 2099.</summary>
    private static void MarkYears(string text, bool[] marked)
    {
        for (var at = 0; at + 4 <= text.Length; at++)
        {
            if (text.AsSpan(at, 2) is not ("19" or "20") || !char.IsAsciiDigit(text[at + 2]) || !char.IsAsciiDigit(text[at + 3])) continue;
            marked.AsSpan(at, 4).Fill(true);
            at += 3;
        }
    }

    private static int LongestRunAt(string text, int at)
    {
        var longest = 0;
        foreach (var run in Runs)
        {
            for (var start = 0; start < run.Length; start++)
            {
                if (run[start] != text[at]) continue;
                foreach (var step in (ReadOnlySpan<int>)[1, -1])
                {
                    var length = 0;
                    while (at + length < text.Length && start + length * step is var i && i >= 0 && i < run.Length && run[i] == text[at + length]) length++;
                    longest = Math.Max(longest, length);
                }
            }
        }
        return longest;
    }
}
