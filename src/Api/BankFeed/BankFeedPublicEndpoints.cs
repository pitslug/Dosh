using System.Text.Json;
using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// The bank feed's one anonymous route at the root (docs/SPEC.md 4.17): <c>/.well-known/jwks.json</c>, GET and HEAD. Each hit reads the
/// two key rows in one query; nothing is held between hits but <see cref="BankFeedKeys"/>'s memo. With nothing to show it
/// writes its own 404 (the web client's fallback would answer 200), with a problem body for GET and no body for HEAD.
/// <see cref="KeySet"/> is the one writer of the key set's text: the admin read's <c>jwksText</c>, the key to paste into
/// openfeed, is the same text.
/// </summary>
public static class BankFeedPublicEndpoints
{
    public const string JwksPath = "/.well-known/jwks.json";

    private static readonly string[] GetAndHead = [HttpMethods.Get, HttpMethods.Head];

    public static void Map(IEndpointRouteBuilder root)
    {
        root.MapMethods(JwksPath, GetAndHead, JwksAsync).AllowAnonymous();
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
        await http.Response.WriteAsync(KeySet(published), ct);
    }

    /// <summary>
    /// The key set's text: the client key's public half only, members in a fixed order, no whitespace. The DPoP key is never
    /// part of the set. Served at <see cref="JwksPath"/> and answered as the admin read's <c>jwksText</c>, so a pasted key and
    /// the hosted one are the same.
    /// </summary>
    public static string KeySet(PublicRsaKey key) => JsonSerializer.Serialize(
        new { keys = new[] { new { kty = "RSA", use = "sig", alg = "PS256", kid = key.Kid, n = key.N, e = key.E } } });

    /// <summary>A 404 of the route's own: a problem body for GET; for HEAD the status alone, with the status pages switched off.</summary>
    internal static async Task NotFoundAsync(HttpContext http, string detail)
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
