using System.Text.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// The two anonymous routes at the root (docs/SPEC.md 4.17): <c>/privacy</c> and <c>/.well-known/jwks.json</c>, GET and HEAD.
/// Each hit reads the rows it needs in one query; nothing is held between hits but <see cref="BankFeedKeys"/>'s memo. A route
/// that has nothing to show writes its own 404 (the web client's fallback would answer 200), with a problem body for GET and
/// no body for HEAD.
/// </summary>
public static class BankFeedPublicEndpoints
{
    public const string PrivacyPath = "/privacy";
    public const string JwksPath = "/.well-known/jwks.json";

    public const string PrivacyPolicy =
        "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    private static readonly string[] GetAndHead = [HttpMethods.Get, HttpMethods.Head];

    public static void Map(IEndpointRouteBuilder root)
    {
        root.MapMethods(PrivacyPath, GetAndHead, PrivacyAsync).AllowAnonymous();
        root.MapMethods(JwksPath, GetAndHead, JwksAsync).AllowAnonymous();
    }

    private static async Task PrivacyAsync(HttpContext http, AppDbContext db, IOptions<AuthSettings> settings, CancellationToken ct)
    {
        var rows = await db.Set<Setting>().AsNoTracking()
            .Where(s => s.Key == BankFeedSettingKeys.OperatorName || s.Key == BankFeedSettingKeys.OperatorContact)
            .Select(s => new { s.Key, s.Value })
            .ToListAsync(ct);
        var name = rows.SingleOrDefault(r => r.Key == BankFeedSettingKeys.OperatorName)?.Value;
        var contact = rows.SingleOrDefault(r => r.Key == BankFeedSettingKeys.OperatorContact)?.Value;

        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(contact))
        {
            await NotFoundAsync(http, "The privacy notice is not published.");
            return;
        }

        http.Response.Headers.ContentSecurityPolicy = PrivacyPolicy;
        http.Response.ContentType = "text/html; charset=utf-8";
        if (HttpMethods.IsHead(http.Request.Method)) return;
        await http.Response.WriteAsync(PrivacyNotice.Render(settings.Value.AppName, name, contact), ct);
    }

    private static async Task JwksAsync(HttpContext http, AppDbContext db, BankFeedKeys keys, CancellationToken ct)
    {
        var rows = await db.Set<Setting>().AsNoTracking()
            .Where(s => s.Key == BankFeedSettingKeys.ClientKey || s.Key == BankFeedSettingKeys.DpopKey)
            .Select(s => new { s.Key, s.Value })
            .ToListAsync(ct);
        var published = keys.Published(
            rows.SingleOrDefault(r => r.Key == BankFeedSettingKeys.ClientKey)?.Value,
            rows.SingleOrDefault(r => r.Key == BankFeedSettingKeys.DpopKey)?.Value);

        http.Response.Headers.XContentTypeOptions = "nosniff";
        if (published is null)
        {
            http.Response.Headers.CacheControl = "no-store";
            await NotFoundAsync(http, "No public key is published.");
            return;
        }

        http.Response.Headers.CacheControl = "no-cache";
        http.Response.ContentType = "application/json";
        if (HttpMethods.IsHead(http.Request.Method)) return;
        // The client key's public half only, members in a fixed order. The DPoP key is never part of the set.
        var set = new { keys = new[] { new { kty = "RSA", use = "sig", alg = "PS256", kid = published.Kid, n = published.N, e = published.E } } };
        await http.Response.WriteAsync(JsonSerializer.Serialize(set), ct);
    }

    /// <summary>A 404 of the route's own: a problem body for GET; for HEAD the status alone, with the status pages switched off.</summary>
    private static async Task NotFoundAsync(HttpContext http, string detail)
    {
        http.Response.StatusCode = StatusCodes.Status404NotFound;
        if (HttpMethods.IsHead(http.Request.Method))
        {
            if (http.Features.Get<IStatusCodePagesFeature>() is { } pages) pages.Enabled = false;
            return;
        }
        await RequestLog.WriteProblemAsync(http, StatusCodes.Status404NotFound, "Not found", detail);
    }
}
