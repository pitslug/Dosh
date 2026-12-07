using System.Security.Cryptography;
using System.Text;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// Where Connect may send the person back to (docs/SPEC.md 4.18 "Connect"): a path in the current budget,
/// <c>/b/{budgetId}</c> alone or followed by <c>/...</c> or <c>?...</c>, of printable ASCII with no fragment, backslash,
/// empty or dot segment, or percent sign in the path. Anything else could leave the budget or the app.
/// </summary>
public static class BankFeedReturn
{
    public const int MaxLength = 1000;
    private const string Prefix = "/b/";

    public static bool IsInBudget(string? value, Guid budgetId)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength || !value.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        foreach (var c in value)
        {
            if (c is <= ' ' or >= (char)0x7F or '\\' or '#' or '"' or '<' or '>' or '`' or '{' or '}' or '|' or '^') return false;
        }
        var query = value.IndexOf('?');
        var path = query < 0 ? value : value[..query];
        var rest = path[Prefix.Length..];
        var slash = rest.IndexOf('/');
        if (!Guid.TryParseExact(slash < 0 ? rest : rest[..slash], "D", out var named) || named != budgetId) return false;
        if (path.Contains("//", StringComparison.Ordinal) || path.Contains('%')) return false;
        return path.Split('/').All(segment => segment is not ("." or ".."));
    }

    /// <summary>The target with one more query parameter.</summary>
    public static string With(string target, string parameter) => target + (target.Contains('?') ? "&" : "?") + parameter;
}

/// <summary>What Connect needs from the instance settings: the signing keys (when ready) and both app IDs.</summary>
internal sealed class BankFeedSetup : IDisposable
{
    private BankFeedSetup(BankFeedSigning? signing, string clientId, string appId)
    {
        Signing = signing;
        ClientId = clientId;
        AppId = appId;
    }

    public BankFeedSigning? Signing { get; }
    public string ClientId { get; }
    public string AppId { get; }

    /// <summary>As the settings GET's <c>connectReady</c>: keys ready and both IDs stored in their shapes.</summary>
    public bool Ready => Signing is not null && BankFeedIds.IsClientId(ClientId) && BankFeedIds.IsAppId(AppId);

    /// <summary>True when a connection was made with these keys and this client ID.</summary>
    public bool Made(BankConnection connection) =>
        Ready && connection.ClientId == ClientId && connection.DpopThumbprint == Signing!.DpopThumbprint;

    public static async Task<BankFeedSetup> ReadAsync(AppDbContext db, BankFeedKeys keys, CancellationToken ct)
    {
        var rows = await db.Set<Setting>().AsNoTracking()
            .Where(s => s.Key == BankFeedSettingKeys.ClientKey || s.Key == BankFeedSettingKeys.DpopKey
                || s.Key == BankFeedSettingKeys.ClientId || s.Key == BankFeedSettingKeys.AppId)
            .ToListAsync(ct);
        string? Value(string key) => rows.SingleOrDefault(r => r.Key == key)?.Value;
        return new BankFeedSetup(keys.LoadSigning(Value(BankFeedSettingKeys.ClientKey), Value(BankFeedSettingKeys.DpopKey)),
            Value(BankFeedSettingKeys.ClientId) ?? "", Value(BankFeedSettingKeys.AppId) ?? "");
    }

    public void Dispose() => Signing?.Dispose();
}

/// <summary>
/// Connecting a bank (docs/SPEC.md 4.18): Connect pushes the authorisation request and keeps a one-time attempt
/// (<see cref="BankFeedStart"/>); the callback checks the state and the issuer and exchanges the code; the consent return
/// confirms a grant openfeed gave after the exchange. The two browser routes check admin themselves and answer every refusal
/// with a redirect carrying a fixed code, never by throwing. Each write is one save. No token, the code, the state or a
/// handle is ever logged, returned or put in an address other than openfeed's own.
/// </summary>
public static class BankFeedConnectEndpoints
{
    public const string NotSetUpCode = "bank_feed_not_set_up";
    public const string ReturnInvalidCode = "bank_feed_return_invalid";
    public const string UnreachableCode = "bank_feed_unreachable";
    public const string BusyCode = "bank_feed_busy";

    public const string NotSetUpText = "Set up the bank feed in Settings first.";
    public const string ReturnInvalidText = "Return to a page of this budget.";
    public const string UnreachableText = "openfeed did not answer. Try again in a few minutes.";
    public const string BusyText = "This bank feed is already being updated.";

    /// <summary>The codes a refused browser route returns with, as <c>?bankFeedError=</c>.</summary>
    public const string StateInvalid = "state_invalid";
    public const string IssuerMismatch = "issuer_mismatch";
    public const string ExchangeFailed = "exchange_failed";
    public const string Declined = "declined";
    public const string NotAdmin = "not_admin";

    /// <summary>How long a connection may wait for consent before the next connect or pull in its budget removes it.</summary>
    public static readonly TimeSpan ConsentWait = TimeSpan.FromHours(1);

    public sealed record ConnectRequest(string? ReturnTo);

    public sealed record ConnectAnswer(string AuthorizationUrl);

    public static void Map(RouteGroupBuilder budget)
    {
        // Admin only, judged in a filter after the budget's access filter, so a non-member gets that filter's 404.
        var admin = budget.MapGroup("/bank-feed").AddEndpointFilter<BankFeedAdminFilter>();
        admin.MapPost("/connect", ConnectAsync);
        admin.MapGet("/connections", BankFeedConnections.ListAsync);
        admin.MapDelete("/connections/{id:guid}", BankFeedConnections.RemoveAsync);

        // The browser routes openfeed redirects to: they check admin themselves and redirect.
        var browser = budget.MapGroup("/bank-feed");
        browser.MapGet("/callback", CallbackAsync);
        browser.MapGet("/consent-return/{handle}", ConsentReturnAsync);
    }

    // ---------- Connect ----------

    private static async Task<IResult> ConnectAsync(ConnectRequest body, HttpContext http, AppDbContext db, CurrentBudget current, BankFeedKeys keys,
        OpenfeedClient client, TimeProvider time, CancellationToken ct)
    {
        var budgetId = current.Required;
        var by = AuthPrincipal.UserId(http.User);
        var logger = AppEvents.Logger(http, AppEvents.BankFeedCategory);
        using var setup = await BankFeedSetup.ReadAsync(db, keys, ct);
        if (!setup.Ready) return Refuse(logger, by, StatusCodes.Status409Conflict, NotSetUpText, NotSetUpCode);
        if (!BankFeedReturn.IsInBudget(body.ReturnTo, budgetId)) return Refuse(logger, by, StatusCodes.Status400BadRequest, ReturnInvalidText, ReturnInvalidCode);
        if (by is not { } userId) return Results.Unauthorized();

        var now = Now(time);
        var start = new BankFeedStart { Id = Handle(), UserId = userId, ReturnTo = body.ReturnTo!, CodeVerifier = Handle(), Nonce = Handle(), CreatedAt = now };
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(start.CodeVerifier)));
        var pushed = await client.PushAsync(setup.Signing!, setup.ClientId, CallbackUri(http, budgetId), challenge, start.Id, start.Nonce, ct);
        if (pushed.Value is not { } address) return Refuse(logger, by, StatusCodes.Status502BadGateway, UnreachableText, UnreachableCode);

        // Housekeeping in the same save: attempts past their life, and connections left waiting for consent an hour.
        // Compared in memory (sqlite cannot compare DateTimeOffset in SQL); a budget holds few of either.
        db.RemoveRange((await db.Set<BankFeedStart>().ToListAsync(ct)).Where(s => s.ExpiredAt(now)));
        db.RemoveRange((await db.Set<BankConnection>().Where(c => c.State == BankConnectionState.AwaitingConsent).ToListAsync(ct))
            .Where(c => now - c.StateSince >= ConsentWait));
        db.Add(start);
        await db.SaveChangesAsync(ct);
        AppEvents.BankFeedConnectStarted(logger, by);
        return Results.Ok(new ConnectAnswer(address.AbsoluteUri));
    }

    // ---------- Callback ----------

    private static async Task<IResult> CallbackAsync(HttpContext http, AppDbContext db, CurrentBudget current, BankFeedKeys keys, BankFeedTokens tokens,
        OpenfeedClient client, BankFeedOptions options, IAuthorizationService authorization, TimeProvider time, CancellationToken ct)
    {
        var budgetId = current.Required;
        var by = AuthPrincipal.UserId(http.User);
        var logger = AppEvents.Logger(http, AppEvents.BankFeedCategory);
        var accounts = AccountsPage(budgetId);
        if (!await IsAdminAsync(http, authorization)) return Back(http, logger, by, accounts, NotAdmin);

        // The state: this budget's (the filter), this person's, used once, unexpired.
        var query = http.Request.Query;
        var state = One(query, "state");
        var start = state is null || state.Length > 64 ? null : await db.Set<BankFeedStart>().SingleOrDefaultAsync(s => s.Id == state, ct);
        if (start is null || by is null || start.UserId != by) return Back(http, logger, by, accounts, StateInvalid);

        // From here the state is used, whatever follows: it is removed in this request's one save.
        var now = Now(time);
        db.Remove(start);
        if (start.ExpiredAt(now)) return await SaveThenBackAsync(start.ReturnTo, StateInvalid);
        if (!IsIssuer(One(query, "iss"), options)) return await SaveThenBackAsync(start.ReturnTo, IssuerMismatch);
        if (One(query, "code") is not { } code) return await SaveThenBackAsync(start.ReturnTo, query.ContainsKey("error") ? Declined : ExchangeFailed);

        using var setup = await BankFeedSetup.ReadAsync(db, keys, ct);
        if (!setup.Ready) return await SaveThenBackAsync(start.ReturnTo, ExchangeFailed);
        var exchanged = await client.ExchangeAsync(setup.Signing!, setup.ClientId, code, start.CodeVerifier, CallbackUri(http, budgetId), ct);
        if (exchanged.Value is not { RefreshToken: { } refreshToken } token) return await SaveThenBackAsync(start.ReturnTo, ExchangeFailed);

        if (token.GrantId is null)
        {
            // No disclosure grant yet: wait for consent at openfeed, which returns the person to the consent-return address.
            var waiting = new BankConnection
            {
                ClientId = setup.ClientId, DpopThumbprint = setup.Signing!.DpopThumbprint, RefreshTokenProtected = tokens.Protect(refreshToken),
                State = BankConnectionState.AwaitingConsent, StateSince = now, ConsentHandle = Handle(), ConsentReturnTo = start.ReturnTo,
                CreatedByUserId = by.Value, CreatedAt = now,
            };
            db.Add(waiting);
            if (await SaveAsync(db, ct) is { } failed) return Back(http, logger, by, accounts, failed);
            AppEvents.BankFeedConsentAwaited(logger, waiting.Id, by);
            var consentReturn = $"{Origin(http)}/api/budgets/{budgetId}/bank-feed/consent-return/{waiting.ConsentHandle}";
            return Results.Redirect(options.Consent.AbsoluteUri + "?appId=" + Uri.EscapeDataString(setup.AppId)
                + "&redirectUri=" + Uri.EscapeDataString(consentReturn));
        }

        if (!BankFeedIds.IsGrantId(token.GrantId)) return await SaveThenBackAsync(start.ReturnTo, ExchangeFailed);
        var connection = await KeepWorkingAsync(db, tokens, setup, token.GrantId, refreshToken, by.Value, now, except: null, ct);
        if (await SaveAsync(db, ct) is { } clash) return Back(http, logger, by, accounts, clash);
        AppEvents.BankFeedConnected(logger, connection.Id, by);
        return Results.Redirect(http.Request.PathBase + BankFeedReturn.With(start.ReturnTo, "bankFeed=connected"));

        async Task<IResult> SaveThenBackAsync(string target, string refusal)
        {
            if (await SaveAsync(db, ct) is { } failed) return Back(http, logger, by, accounts, failed);
            return Back(http, logger, by, target, refusal);
        }
    }

    // ---------- Consent return ----------

    private static async Task<IResult> ConsentReturnAsync(string handle, HttpContext http, AppDbContext db, CurrentBudget current, BankFeedKeys keys,
        BankFeedTokens tokens, OpenfeedClient client, IAuthorizationService authorization, TimeProvider time, CancellationToken ct)
    {
        var budgetId = current.Required;
        var by = AuthPrincipal.UserId(http.User);
        var logger = AppEvents.Logger(http, AppEvents.BankFeedCategory);
        var accounts = AccountsPage(budgetId);
        if (!await IsAdminAsync(http, authorization)) return Back(http, logger, by, accounts, NotAdmin);

        var waiting = handle.Length > 64 ? null : await db.Set<BankConnection>()
            .SingleOrDefaultAsync(c => c.ConsentHandle == handle && c.State == BankConnectionState.AwaitingConsent, ct);
        if (waiting is null || by is null || waiting.CreatedByUserId != by) return Back(http, logger, by, accounts, Declined);
        var back = waiting.ConsentReturnTo ?? accounts;
        var now = Now(time);

        // Anything but a confirmed grant ends the attempt: the waiting connection is removed in this request's one save.
        var query = http.Request.Query;
        var grantId = One(query, "grantId");
        if (now - waiting.StateSince >= ConsentWait || One(query, "consented") != "true" || grantId is null || !BankFeedIds.IsGrantId(grantId))
            return await DeclineAsync();
        using var setup = await BankFeedSetup.ReadAsync(db, keys, ct);
        if (!setup.Made(waiting) || tokens.Unprotect(waiting.RefreshTokenProtected) is not { } stored) return await DeclineAsync();
        var refreshed = await client.RefreshAsync(setup.Signing!, setup.ClientId, stored, ct);
        if (refreshed.Value is not { GrantId: { } confirmed } token || !string.Equals(confirmed, grantId, StringComparison.OrdinalIgnoreCase))
            return await DeclineAsync();

        var connection = await KeepWorkingAsync(db, tokens, setup, grantId, token.RefreshToken ?? stored, by.Value, now, except: waiting, ct);
        if (await SaveAsync(db, ct) is { } clash) return Back(http, logger, by, accounts, clash);
        AppEvents.BankFeedConnected(logger, connection.Id, by);
        return Results.Redirect(http.Request.PathBase + BankFeedReturn.With(back, "bankFeed=connected"));

        async Task<IResult> DeclineAsync()
        {
            db.Remove(waiting);
            if (await SaveAsync(db, ct) is { } failed) return Back(http, logger, by, accounts, failed);
            return Back(http, logger, by, back, Declined);
        }
    }

    /// <summary>
    /// The connection that now holds <paramref name="grantId"/>, tracked and changed, not saved: the budget's connection with
    /// that grant (the same grant resumes it, and every link it has), else <paramref name="except"/> (the one waiting for
    /// consent), else a new one. A waiting connection the grant's existing connection takes over is removed.
    /// </summary>
    private static async Task<BankConnection> KeepWorkingAsync(AppDbContext db, BankFeedTokens tokens, BankFeedSetup setup, string grantId, string refreshToken,
        Guid by, DateTimeOffset now, BankConnection? except, CancellationToken ct)
    {
        var grant = grantId.ToLowerInvariant();
        var exceptId = except?.Id;
        var connection = await db.Set<BankConnection>().SingleOrDefaultAsync(c => c.GrantId == grant && c.Id != exceptId, ct);
        if (connection is null)
        {
            connection = except ?? new BankConnection { CreatedByUserId = by, CreatedAt = now, StateSince = now };
            if (except is null) db.Add(connection);
        }
        else if (except is not null)
        {
            db.Remove(except);
        }
        connection.GrantId = grant;
        connection.ClientId = setup.ClientId;
        connection.DpopThumbprint = setup.Signing!.DpopThumbprint;
        connection.RefreshTokenProtected = tokens.Protect(refreshToken);
        connection.ConsentHandle = null;
        connection.ConsentReturnTo = null;
        connection.TroubleSince = null;
        connection.SetState(BankConnectionState.Working, now);
        return connection;
    }

    /// <summary>The one save of a browser route; a lost race is a refusal code, never a throw.</summary>
    private static async Task<string?> SaveAsync(AppDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            // The state or the handle was used, or the connection changed, by another request in the meantime.
            return StateInvalid;
        }
        catch (DbUpdateException)
        {
            // Another request saved the same grant first.
            return ExchangeFailed;
        }
    }

    // ---------- helpers ----------

    private static async Task<bool> IsAdminAsync(HttpContext http, IAuthorizationService authorization) =>
        (await authorization.AuthorizeAsync(http.User, AuthNames.AdminPolicy)).Succeeded;

    /// <summary><c>iss</c> must be the configured issuer, a trailing slash aside (RFC 9207); a missing one is not.</summary>
    private static bool IsIssuer(string? iss, BankFeedOptions options) =>
        iss is not null && string.Equals(iss.TrimEnd('/'), options.IssuerText, StringComparison.Ordinal);

    /// <summary>A query value sent exactly once, else null.</summary>
    private static string? One(IQueryCollection query, string name) =>
        query.TryGetValue(name, out var values) && values.Count == 1 && !string.IsNullOrEmpty(values[0]) ? values[0] : null;

    private static string AccountsPage(Guid budgetId) => $"/b/{budgetId}/accounts";

    private static string Origin(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";

    /// <summary>The callback address, built from the request as the privacy notice's address is.</summary>
    private static Uri CallbackUri(HttpContext http, Guid budgetId) => new($"{Origin(http)}/api/budgets/{budgetId}/bank-feed/callback");

    /// <summary>32 random bytes, base64url (43 characters).</summary>
    private static string Handle() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    /// <summary>Now, to the microsecond, as Postgres keeps it.</summary>
    private static DateTimeOffset Now(TimeProvider time)
    {
        var now = time.GetUtcNow();
        return now.AddTicks(-(now.Ticks % 10));
    }

    private static IResult Back(HttpContext http, ILogger logger, Guid? by, string target, string code)
    {
        AppEvents.BankFeedConnectRefused(logger, code, by);
        return Results.Redirect(http.Request.PathBase + BankFeedReturn.With(target, "bankFeedError=" + code));
    }

    private static IResult Refuse(ILogger logger, Guid? by, int status, string detail, string code)
    {
        AppEvents.BankFeedConnectRefused(logger, code, by);
        return Problem(status, detail, code);
    }

    internal static IResult Problem(int status, string detail, string code) =>
        Results.Problem(title: status == StatusCodes.Status400BadRequest ? "Check the details" : "Not allowed", detail: detail, statusCode: status,
            extensions: new Dictionary<string, object?> { ["code"] = code });
}

/// <summary>Lets a request on only if <see cref="AuthNames.AdminPolicy"/> passes; runs after the budget's access filter.</summary>
internal sealed class BankFeedAdminFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
        if (!(await authorization.AuthorizeAsync(http.User, AuthNames.AdminPolicy)).Succeeded)
            return Results.Problem(title: "Forbidden", detail: "Only an admin can manage bank feeds.", statusCode: StatusCodes.Status403Forbidden);
        return await next(context);
    }
}
