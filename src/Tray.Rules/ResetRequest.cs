using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Budgeting.Tray.Rules;

/// <summary>
/// A password reset from the tray (docs/SPEC.md 4.34 "Reset password"): the dialog's checks, the file the server's
/// recovery reads, and the words for its outcome.
/// </summary>
public sealed partial record ResetRequest(string Username, string Password)
{
    /// <summary>Printing a request (<c>ToString</c>, and so anything holding it) never shows the password.</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Username = ").Append(Username).Append(", Password = (redacted)");
        return true;
    }

    /// <summary>The request file's name in the data folder's <c>config</c>.</summary>
    public const string RequestFileName = "reset.txt";

    /// <summary>The file recovery writes its outcome to, beside the request.</summary>
    public const string OutcomeFileName = "reset-outcome.txt";

    [GeneratedRegex("^[0-9a-f]{32}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex NonceShape();

    /// <summary>
    /// The dialog's words for what it refuses (an empty box, a line break in any box, two passwords that differ), or
    /// null when the boxes may be sent. The server judges the password itself.
    /// </summary>
    public static string? Refusal(string user, string password, string again)
    {
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password) || string.IsNullOrEmpty(again))
            return TrayWords.ResetEmpty;
        if (HasLineBreak(user) || HasLineBreak(password) || HasLineBreak(again))
            return TrayWords.ResetLineBreak;
        if (!string.Equals(password, again, StringComparison.Ordinal))
            return TrayWords.ResetDiffer;
        return null;
    }

    private static bool HasLineBreak(string value) => value.Contains('\n') || value.Contains('\r');

    /// <summary>
    /// The request file's text: the username, the password and the nonce, each on its own line. Recovery reads only the
    /// first two; the nonce makes every reset's file unique. Written as UTF-8 with no byte order mark.
    /// </summary>
    public string FileText(string nonceHex)
    {
        if (!NonceShape().IsMatch(nonceHex))
            throw new ArgumentException("The nonce is 32 lowercase hex characters.", nameof(nonceHex));
        if (Refusal(Username, Password, Password) is not null)
            throw new ArgumentException("A reset needs a username and a password, neither with a line break.");
        return Username + "\n" + Password + "\n" + nonceHex + "\n";
    }

    /// <summary>
    /// Writes <see cref="FileText"/> to <paramref name="path"/> as UTF-8 with no byte order mark (recovery would read one
    /// as part of the username), straight to the file and never through a temporary one, so no copy of the password is
    /// left beside it.
    /// </summary>
    public void WriteTo(string path, string nonceHex) =>
        File.WriteAllText(path, FileText(nonceHex), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    /// <summary>A new nonce: 32 random lowercase hex characters.</summary>
    public static string NewNonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>
    /// The words for recovery's outcome: done; done but the user is turned off, or password sign-in is off, so they still
    /// cannot sign in (the Windows app's reset changes the password alone, docs/SPEC.md 4.34); no such user; or could not be
    /// set for anything else (another word, or no outcome file at all). Each is true for the state the reset leaves.
    /// </summary>
    public static string OutcomeWords(string? outcome, string username) => outcome?.Trim() switch
    {
        "applied" => TrayWords.ResetDone,
        "applied_turned_off" => string.Format(System.Globalization.CultureInfo.InvariantCulture, TrayWords.ResetDoneTurnedOff, username),
        "applied_password_off" => TrayWords.ResetDonePasswordOff,
        "unknown_user" => string.Format(System.Globalization.CultureInfo.InvariantCulture, TrayWords.ResetUnknownUser, username),
        _ => TrayWords.ResetFailed,
    };
}
