namespace Budgeting.Api.Auth;

/// <summary>
/// A GET that sends the browser to single sign-on leaves cookies behind (about 390 bytes a start), so another site loading
/// it in hidden pictures could pile them up until the browser's requests are too large to answer (docs/SPEC.md 4.1d).
/// </summary>
public static class OpenedByTheBrowser
{
    /// <summary>
    /// Refuses a request the browser says is for part of a page: <c>Sec-Fetch-Dest</c>, which no page can set or change, is
    /// there and is not <c>document</c>. A browser that does not send it (an old one, or any over plain http) is let through.
    /// </summary>
    public static RouteHandlerBuilder OnlyOpenedByTheBrowser(this RouteHandlerBuilder endpoint) =>
        endpoint.AddEndpointFilter(async (context, next) =>
            context.HttpContext.Request.Headers.TryGetValue("Sec-Fetch-Dest", out var destination) && destination != "document"
                ? AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Sign-in could not start", "Open single sign-on from its button, not from inside another page.")
                : await next(context));
}
