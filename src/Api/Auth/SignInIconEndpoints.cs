using System.Security.Cryptography;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>
/// The single sign-on button's icon (docs/SPEC.md 4.1c): admin-only <c>PUT</c> and <c>DELETE /auth/settings/icon</c>,
/// and the anonymous <c>GET /auth/oidc/icon</c>. The icon is cosmetic and grants nothing, so changing it needs no fresh
/// sign-in. The kind comes from the bytes, the body is read only up to the limit, and the image is served inert.
/// </summary>
public static class SignInIconEndpoints
{
    /// <summary>The largest icon accepted, in bytes (64 KB).</summary>
    public const int MaxBytes = 64 * 1024;

    public const string IconPath = "/api/auth/oidc/icon";
    public const string WrongKindDetail = "Use a PNG, JPEG, WebP or SVG image.";
    public const string TooLargeDetail = "Use an image of at most 64 KB.";
    public const string ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";

    public static void Map(IEndpointRouteBuilder api)
    {
        var admin = api.MapGroup("/auth/settings/icon").RequireAuthorization(AuthNames.AdminPolicy);
        admin.MapPut("", UploadAsync);
        admin.MapDelete("", RemoveAsync);

        api.MapGet("/auth/oidc/icon", GetAsync).AllowAnonymous();
    }

    /// <summary>The address of the current icon, carrying the start of its hash, or null when there is none.</summary>
    public static async Task<string?> UrlAsync(AppDbContext db, CancellationToken ct)
    {
        var hash = await db.Set<StoredImage>().AsNoTracking()
            .Where(i => i.Key == StoredImage.OidcIconKey).Select(i => i.Sha256).SingleOrDefaultAsync(ct);
        return hash is null ? null : $"{IconPath}?v={hash[..12]}";
    }

    private static async Task<IResult> UploadAsync(HttpContext http, AppDbContext db, SignInSettingsService settings, KeyStorageStatus keys,
        TimeProvider time, ILogger<SignInSettingsService> logger, CancellationToken ct)
    {
        // Never buffer an unbounded body: read at most one byte past the limit.
        if (http.Request.ContentLength > MaxBytes) return TooLarge();
        var buffer = new byte[MaxBytes + 1];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await http.Request.Body.ReadAsync(buffer.AsMemory(length), ct);
            if (read == 0) break;
            length += read;
        }
        if (length > MaxBytes) return TooLarge();

        var bytes = buffer[..length];
        if (ImageKinds.Detect(bytes) is not { } contentType)
            return AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Not an image this can use", WrongKindDetail);

        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var inserted = await StoreAsync(db, contentType, bytes, hash, time, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (inserted && !Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(ex))
        {
            // Most likely another upload inserted the one row first: replace that row instead. If the row is
            // still not there the failure was something else, and it is not dressed up as a clash.
            db.ChangeTracker.Clear();
            if (await StoreAsync(db, contentType, bytes, hash, time, ct)) throw;
            await db.SaveChangesAsync(ct);
        }

        logger.LogInformation("User {UserId} set the single sign-on button icon ({ContentType}, {Length} bytes).",
            AuthPrincipal.UserId(http.User), contentType, length);
        return Results.Ok(await SignInSettingsEndpoints.BuildResponseAsync(http, settings.Current, keys, db, ct));
    }

    /// <summary>Puts the image into the one row, adding the row if there is none. True if it added it.</summary>
    private static async Task<bool> StoreAsync(AppDbContext db, string contentType, byte[] bytes, string hash, TimeProvider time, CancellationToken ct)
    {
        var row = await db.Set<StoredImage>().SingleOrDefaultAsync(i => i.Key == StoredImage.OidcIconKey, ct);
        if (row is null)
        {
            db.Add(new StoredImage { Key = StoredImage.OidcIconKey, ContentType = contentType, Bytes = bytes, Sha256 = hash, UpdatedAt = time.GetUtcNow() });
            return true;
        }
        row.ContentType = contentType;
        row.Bytes = bytes;
        row.Sha256 = hash;
        row.UpdatedAt = time.GetUtcNow();
        return false;
    }

    private static async Task<IResult> RemoveAsync(HttpContext http, AppDbContext db, SignInSettingsService settings, KeyStorageStatus keys,
        ILogger<SignInSettingsService> logger, CancellationToken ct)
    {
        var row = await db.Set<StoredImage>().SingleOrDefaultAsync(i => i.Key == StoredImage.OidcIconKey, ct);
        if (row is not null)
        {
            db.Remove(row);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another request removed it first; it is gone either way.
                db.ChangeTracker.Clear();
            }
            logger.LogInformation("User {UserId} removed the single sign-on button icon.", AuthPrincipal.UserId(http.User));
        }
        return Results.Ok(await SignInSettingsEndpoints.BuildResponseAsync(http, settings.Current, keys, db, ct));
    }

    /// <summary>
    /// Serves the stored bytes as they are, inert even when opened directly. The hashed address is cached for a year;
    /// any other <paramref name="v"/> still gets the current image, but uncached. Every answer, an error included (the
    /// request log clears the headers before it writes a 500), carries <c>nosniff</c> and the sandboxing policy: they are set
    /// as the response starts.
    /// </summary>
    private static async Task<IResult> GetAsync(string? v, HttpContext http, AppDbContext db, CancellationToken ct)
    {
        var headers = http.Response.Headers;
        http.Response.OnStarting(static state =>
        {
            var started = ((HttpResponse)state).Headers;
            started.XContentTypeOptions = "nosniff";
            started.ContentSecurityPolicy = ContentSecurityPolicy;
            return Task.CompletedTask;
        }, http.Response);

        var image = await db.Set<StoredImage>().AsNoTracking().SingleOrDefaultAsync(i => i.Key == StoredImage.OidcIconKey, ct);
        if (image is null)
        {
            headers.CacheControl = "no-store";
            return AuthEndpoints.Problem(StatusCodes.Status404NotFound, "Not found", "No icon has been set for the single sign-on button.");
        }

        headers.ContentDisposition = "inline; filename=\"icon\"";
        headers.CacheControl = string.Equals(v, image.Sha256[..12], StringComparison.Ordinal)
            ? "public, max-age=31536000, immutable"
            : "no-cache";
        return Results.Bytes(image.Bytes, image.ContentType);
    }

    private static IResult TooLarge() =>
        AuthEndpoints.Problem(StatusCodes.Status413PayloadTooLarge, "Image too large", TooLargeDetail);
}
