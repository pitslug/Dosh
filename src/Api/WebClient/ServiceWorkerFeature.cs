using System.Collections.Concurrent;
using Budgeting.Api.About;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.WebClient;

/// <summary>
/// The app's address may have been another program's before (docs/SPEC.md 4.34 "Pages left behind"), and a browser keeps some of
/// what a page leaves: a service worker, and copies of files. No code of the app's registers a service worker, so a browser
/// asking for one's script, whatever the path, is always given <see cref="Script"/>, which removes it. On the Windows app the
/// page the tray opens, a password sign-in, and each session's first answer after a start (<see cref="CacheEmptied"/>) also empty
/// the browser's cache for the address.
/// <para>
/// <c>Clear-Site-Data</c> never names cookies: every port of 127.0.0.1 shares them. A browser reads it only over HTTPS or on
/// this PC's own address, which are the only places it allows a service worker.
/// </para>
/// Added through an <see cref="IStartupFilter"/>, so it runs before static files, sign-in and every endpoint. Features register
/// in the order of their names, which puts it behind host filtering and inside <see cref="SecurityHeadersFeature"/>.
/// </summary>
public sealed class ServiceWorkerFeature : IFeature
{
    private const string ClearSiteData = "Clear-Site-Data";

    /// <summary>The query the tray adds to the address it opens (<c>PageAddress</c> in <c>Tray.Rules</c>), which the page takes out again.</summary>
    internal const string OpenedQuery = "opened";

    /// <summary>
    /// Takes over at once, removes itself, then has its pages load again. In that order, because a page that loads with no
    /// worker left cannot start this again. A page's fragment is left off: with one, the browser would only scroll. Last, it asks
    /// for the address's storage to be emptied (<see cref="Removed"/>). That is not on the script's own answer, because it takes
    /// the worker with it before the script has run, and the page left behind would stay on the screen; it is asked for after a
    /// few seconds all the same, for an old worker that does not let go.
    /// </summary>
    internal const string Script = """
        const empty = () => fetch('/', { headers: { 'Service-Worker': 'removed' } }).catch(() => {});
        self.addEventListener('install', () => { self.skipWaiting(); setTimeout(empty, 3000); });
        self.addEventListener('activate', (event) => event.waitUntil((async () => {
          await self.clients.claim();
          await self.registration.unregister();
          for (const page of await self.clients.matchAll({ type: 'window' })) page.navigate(page.url.split('#')[0]).catch(() => {});
          await empty();
        })()));

        """;

    /// <summary>What <see cref="Script"/> says it is, in the header a browser asks for a worker's script with.</summary>
    private const string Removed = "removed";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        // Read here as AboutFeature does, never resolved: a bad value is InstallStartup's to refuse, with its own words.
        var onWindows = InstallSettings.Parse(configuration, out _) is { Kind: InstallKind.Windows };
        services.AddSingleton<IStartupFilter>(new Filter(onWindows));
        services.AddSingleton(new CacheEmptied(onWindows));
    }

    public void MapEndpoints(IEndpointRouteBuilder api) { }

    /// <summary>Has the browser fetch every file for this address again.</summary>
    internal static void ClearCache(HttpResponse response) => response.Headers[ClearSiteData] = "\"cache\"";

    private sealed class Filter(bool onWindows) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                var request = context.Request;
                // A browser only ever gets the script: any other method goes on, so no write is answered as if it had been made.
                if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)) return nextMiddleware(context);
                var worker = request.Headers["Service-Worker"];
                if (worker == "script") return AnswerAsync(context);
                if (worker == Removed) return EmptyAsync(context.Response);
                if (onWindows && request.Path == "/" && request.Query.ContainsKey(OpenedQuery)) ClearCache(context.Response);
                return nextMiddleware(context);
            });
            next(app);
        };
    }

    private static Task AnswerAsync(HttpContext context)
    {
        var response = context.Response;
        response.ContentType = "text/javascript; charset=utf-8";
        response.ContentLength = Script.Length; // ASCII
        response.Headers.CacheControl = "no-store";
        ClearCache(response);
        // A worker may reach further than the folder of its script, and the browser takes a new script for it only with this.
        response.Headers["Service-Worker-Allowed"] = "/";
        return HttpMethods.IsHead(context.Request.Method) ? Task.CompletedTask : response.WriteAsync(Script, context.RequestAborted);
    }

    private static Task EmptyAsync(HttpResponse response)
    {
        response.StatusCode = StatusCodes.Status204NoContent;
        response.Headers.CacheControl = "no-store";
        response.Headers[ClearSiteData] = "\"cache\", \"storage\"";
        return Task.CompletedTask;
    }
}

/// <summary>
/// Which sessions have had the browser's cache for the address emptied since this server started (docs/SPEC.md 4.34 "Pages left
/// behind"), on the Windows app only: elsewhere nothing is emptied or kept. A browser may ask for a worker's script through its
/// cache, so a copy another program left there would keep that worker; and a tab kept open, or a page opened from a bookmark,
/// never loads the address the tray opens. Holds only the ids of sessions that passed the cookie's check.
/// </summary>
public sealed class CacheEmptied(bool onWindows)
{
    private readonly ConcurrentDictionary<Guid, byte> _sessions = new();

    /// <summary>On a session's first signed-in answer under <c>/api</c>; its later answers leave the cache alone.</summary>
    public void OnAnswer(HttpContext context, Guid sessionId)
    {
        if (!onWindows || !context.Request.Path.StartsWithSegments("/api") || _sessions.ContainsKey(sessionId)) return;
        // Only as the answer starts: the request log clears an answer's headers before it writes an error in its place, and a
        // request that never gets an answer is no answer.
        context.Response.OnStarting(() =>
        {
            if (_sessions.TryAdd(sessionId, 0)) ServiceWorkerFeature.ClearCache(context.Response);
            return Task.CompletedTask;
        });
    }

    /// <summary>On a password sign-in's own answer, so the session's next one does not do it again.</summary>
    public void OnSignIn(HttpContext context, Guid sessionId)
    {
        if (!onWindows) return;
        _sessions.TryAdd(sessionId, 0);
        ServiceWorkerFeature.ClearCache(context.Response);
    }
}
