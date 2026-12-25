using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Auth;

/// <summary>A code held for the browser's yes: the code, who it signs in, the session it started, and the page's one-time value.</summary>
public sealed record HeldAppSignIn(string Code, Guid UserId, Guid SessionId, string FormValue);

/// <summary>
/// Codes made for the phone app (docs/SPEC.md 4.41) held until the person says yes on the server's own page. In memory only,
/// as the codes are: each under the SHA-256 of a secret only the browser holds (a cookie, <see cref="AppSignInConfirm"/>), for
/// <see cref="AppSignInCodes.Lifetime"/> and one answer, at most <see cref="AppSignInCodes.MaxCodes"/> of them. A page never
/// answered releases nothing, and its code expires as every code does.
/// </summary>
public sealed class AppSignInHolds(TimeProvider time)
{
    private sealed record Held(byte[] Hash, DateTimeOffset MadeAt, HeldAppSignIn SignIn)
    {
        /// <summary>Continue was pressed: a repeat press (a double tap whose first navigation the browser dropped) gets the same answer.</summary>
        public bool Continued { get; set; }
    }

    private readonly object _lock = new();
    private readonly List<Held> _held = []; // oldest first

    /// <summary>Holds <paramref name="code"/>; returns the browser's secret (for its cookie).</summary>
    public string Hold(string code, Guid userId, Guid sessionId)
    {
        var secret = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var held = new HeldAppSignIn(code, userId, sessionId, Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)));
        var now = time.GetUtcNow();
        lock (_lock)
        {
            RemoveExpired(now);
            if (_held.Count >= AppSignInCodes.MaxCodes) _held.RemoveAt(0);
            _held.Add(new Held(HashOf(secret), now, held));
        }
        return secret;
    }

    /// <summary>What the browser holding <paramref name="secret"/> is still being asked about, or null; nothing is taken.</summary>
    public HeldAppSignIn? Peek(string? secret)
    {
        lock (_lock)
        {
            RemoveExpired(time.GetUtcNow());
            return Find(secret) is var at and >= 0 && !_held[at].Continued ? _held[at].SignIn : null;
        }
    }

    /// <summary>
    /// The browser's answer, given only with <paramref name="formValue"/>, the page's value for the browser holding
    /// <paramref name="secret"/>; anything else changes nothing and returns null. Continue marks the hold answered and keeps
    /// it until it expires, so a repeat Continue gets the same code (a double tap whose first navigation the browser dropped
    /// must not lose the sign-in); Cancel takes it out. After Continue, only Continue is answered.
    /// </summary>
    public HeldAppSignIn? Answer(string? secret, string? formValue, bool continuing)
    {
        lock (_lock)
        {
            RemoveExpired(time.GetUtcNow());
            var at = Find(secret);
            if (at < 0 || formValue is null) return null;
            var held = _held[at];
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(held.SignIn.FormValue), Encoding.UTF8.GetBytes(formValue))) return null;
            if (continuing) held.Continued = true;
            else if (held.Continued) return null;
            else _held.RemoveAt(at);
            return held.SignIn;
        }
    }

    private int Find(string? secret)
    {
        if (!AppSignInCodes.IsChallenge(secret)) return -1; // the same shape: 43 characters of base64url
        var hash = HashOf(secret!);
        return _held.FindIndex(h => CryptographicOperations.FixedTimeEquals(h.Hash, hash));
    }

    private void RemoveExpired(DateTimeOffset now) => _held.RemoveAll(h => (now - h.MadeAt).Duration() >= AppSignInCodes.Lifetime);

    private static byte[] HashOf(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
}

/// <summary>
/// The server's own page between single sign-on and the phone app (owner, 21 December 2026; docs/SPEC.md 4.41): "Sign in to
/// the {app} app on this phone as {name}?" with Continue and Cancel. <c>OnTicketReceived</c> makes the code as before and
/// holds it here (<see cref="AppSignInHolds"/>), sending the browser to this page with a cookie only this page's path gets
/// (HttpOnly, SameSite=Lax, so another site's form post carries none). Continue is a form post carrying the page's one-time
/// value as well as the cookie; it sends the browser on to the app's address with the code, exactly as the handover did
/// before. Cancel spends the code and removes the session it started. A page answered by another browser, with the wrong
/// value, late or twice releases nothing. Server-rendered and self-contained: it is reached before any session exists, and a
/// page of the web client would need the code to cross into script. Outside <c>/api</c> (<see cref="Path"/>), because a plain
/// form cannot send <c>X-Requested-With</c>; every method is mapped, so nothing falls through to the web client.
/// </summary>
public static class AppSignInConfirm
{
    public const string Path = "/app-sign-in";
    public const string CookieName = "app_sign_in";
    private const string ValueField = "confirm";
    private const string AnswerField = "answer";

    /// <summary>The page's own policy: nothing loads, and its one form may go only here and on to the app's address.</summary>
    public const string ContentSecurityPolicy =
        "default-src 'none'; style-src 'unsafe-inline'; form-action 'self' " + AppAddress.Id + ":; frame-ancestors 'none'; base-uri 'none'";

    public const string ExpiredText = "This sign-in has expired or was already answered. Start again in the app.";
    public const string CancelledText = "Sign-in cancelled. The app was not signed in. You can close this page.";

    /// <summary>Holds the code for the browser and sends it to the page. Called only by <c>OnTicketReceived</c>, which made the code.</summary>
    internal static void SendToPage(HttpContext http, string code, Guid userId, Guid sessionId)
    {
        var secret = http.RequestServices.GetRequiredService<AppSignInHolds>().Hold(code, userId, sessionId);
        http.Response.Cookies.Append(CookieName, secret, CookieFor(http, AppSignInCodes.Lifetime));
        http.Response.Redirect(http.Request.PathBase + Path);
    }

    public static void Map(IEndpointRouteBuilder root) => root.Map(Path, (Delegate)HandleAsync).AllowAnonymous().WithBodyLimit(BodyLimits.Anonymous);

    private static async Task<IResult> HandleAsync(HttpContext http)
    {
        var method = http.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method)) return await PageAsync(http);
        if (HttpMethods.IsPost(method)) return await AnswerAsync(http);
        http.Response.Headers.Allow = "GET, HEAD, POST";
        return Page(http, StatusCodes.Status405MethodNotAllowed, "Not here", ExpiredText);
    }

    private static async Task<IResult> PageAsync(HttpContext http)
    {
        var held = http.RequestServices.GetRequiredService<AppSignInHolds>().Peek(http.Request.Cookies[CookieName]);
        if (held is null) return Page(http, StatusCodes.Status200OK, "Sign-in expired", ExpiredText);
        var db = http.RequestServices.GetRequiredService<AppDbContext>();
        var name = await db.Set<User>().AsNoTracking().Where(u => u.Id == held.UserId).Select(u => u.DisplayName).SingleOrDefaultAsync(http.RequestAborted);
        if (name is null) return Page(http, StatusCodes.Status200OK, "Sign-in expired", ExpiredText);
        var appName = http.RequestServices.GetRequiredService<IOptions<AuthSettings>>().Value.AppName;
        var question = $"Sign in to the {appName} app on this phone as {name}?";
        var form = $"""
            <form method="post" action="{Encode(http.Request.PathBase + Path)}">
            <input type="hidden" name="{ValueField}" value="{held.FormValue}">
            <button type="submit" name="{AnswerField}" value="continue">Continue</button>
            <button type="submit" name="{AnswerField}" value="cancel">Cancel</button>
            </form>
            """;
        return Page(http, StatusCodes.Status200OK, appName, question, form);
    }

    private static async Task<IResult> AnswerAsync(HttpContext http)
    {
        var services = http.RequestServices;
        IFormCollection form;
        try
        {
            // A form of two short fields: anything larger is no answer, and is never buffered whole.
            if (!http.Request.HasFormContentType || http.Request.ContentLength is null or > 1024) return Refused(http);
            form = await new FormFeature(http.Request, new FormOptions { ValueCountLimit = 4, KeyLengthLimit = 16, ValueLengthLimit = 64, BufferBody = false })
                .ReadFormAsync(http.RequestAborted);
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or IOException)
        {
            return Refused(http);
        }
        var continuing = One(form, AnswerField) == "continue";
        var held = services.GetRequiredService<AppSignInHolds>().Answer(http.Request.Cookies[CookieName], One(form, ValueField), continuing);
        if (held is null) return Refused(http);
        var logger = AppEvents.Logger(http, AppEvents.SignInCategory);

        if (continuing)
        {
            // The cookie stays until it expires with the hold, so a repeat Continue is answered the same way.
            AppEvents.AppSignInConfirmed(logger, held.UserId);
            // The handover as it always was: the app's fixed address with the code. 303, so the browser follows with a GET.
            http.Response.Headers.CacheControl = "no-store";
            return new SeeOther(AppAddress.SignedIn + "?code=" + held.Code);
        }

        // Cancel (or any other answer): the code can never be swapped, and the session it would have given the app is ended.
        http.Response.Cookies.Delete(CookieName, CookieFor(http, null));
        services.GetRequiredService<AppSignInCodes>().Take(held.Code);
        await services.GetRequiredService<SessionStore>().RemoveAsync([held.SessionId]);
        AppEvents.AppSignInCancelled(logger, held.UserId);
        return Page(http, StatusCodes.Status200OK, "Sign-in cancelled", CancelledText);
    }

    private static IResult Refused(HttpContext http) => Page(http, StatusCodes.Status400BadRequest, "Sign-in expired", ExpiredText);

    private static string? One(IFormCollection form, string name) => form.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;

    private static CookieOptions CookieFor(HttpContext http, TimeSpan? lifetime) => new()
    {
        HttpOnly = true,
        Secure = http.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = http.Request.PathBase + Path,
        MaxAge = lifetime,
        IsEssential = true,
    };

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    /// <summary>A small page of the server's own: every text HTML-encoded, never stored, never framed.</summary>
    private static IResult Page(HttpContext http, int status, string title, string text, string? form = null)
    {
        var headers = http.Response.Headers;
        headers.CacheControl = "no-store";
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        var html = $"""
            <!DOCTYPE html>
            <html lang="en-AU">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{Encode(title)}</title>
            <style>body{"{"}font-family:system-ui,sans-serif;margin:2rem auto;max-width:28rem;padding:0 1rem;line-height:1.4{"}"}button{"{"}font:inherit;padding:.6rem 1.2rem;margin:.5rem .5rem 0 0{"}"}</style></head>
            <body><p>{Encode(text)}</p>{form ?? ""}</body>
            </html>
            """;
        return Results.Content(html, "text/html; charset=utf-8", Encoding.UTF8, status);
    }

    /// <summary>A 303 See Other to <paramref name="location"/>.</summary>
    private sealed class SeeOther(string location) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = StatusCodes.Status303SeeOther;
            httpContext.Response.Headers.Location = location;
            return Task.CompletedTask;
        }
    }
}
