namespace Budgeting.Api.Auth;

public static class ReturnUrl
{
    /// <summary>
    /// A return URL is honoured only if it is a local path: it starts with a single <c>/</c> and its second
    /// character is neither <c>/</c> nor <c>\</c> (browsers treat both as the start of another host).
    /// Anything else becomes <c>/</c>. Control characters are refused too, because browsers drop tabs and
    /// newlines from URLs, which would turn <c>/&lt;tab&gt;/evil.example</c> into <c>//evil.example</c>.
    /// </summary>
    public static string MakeSafe(string? returnUrl)
    {
        if (string.IsNullOrEmpty(returnUrl) || returnUrl[0] != '/') return "/";
        if (returnUrl.Length > 1 && returnUrl[1] is '/' or '\\') return "/";
        if (returnUrl.Any(char.IsControl)) return "/";
        return returnUrl;
    }
}
