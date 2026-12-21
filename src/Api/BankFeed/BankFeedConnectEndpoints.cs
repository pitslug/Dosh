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
    private BankFeedSetup(BankFeedSigning? signing, string? dpopThumbprint, string clientId, string appId)
    {
        Signing = signing;
        DpopThumbprint = signing?.DpopThumbprint ?? dpopThumbprint;
        ClientId = clientId;
        AppId = appId;
    }

    /// <summary>The private keys, ready to sign; null when not ready, and always null from <see cref="ReadForViewAsync"/>.</summary>
    public BankFeedSigning? Signing { get; }

    /// <summary>The current DPoP key's thumbprint when the pair is ready.</summary>
    public string? DpopThumbprint { get; }

    public string ClientId { get; }
    public string AppId { get; }

    /// <summary>As the settings GET's <c>connectReady</c>: keys ready and both IDs stored in their shapes.</summary>
    public bool Ready => Signing is not null && BankFeedIds.IsClientId(ClientId) && BankFeedIds.IsAppId(AppId);

    /// <summary>True when a connection was made with these keys and this client ID.</summary>
    public bool Made(BankConnection connection) =>
        DpopThumbprint is not null && BankFeedIds.IsClientId(ClientId) && BankFeedIds.IsAppId(AppId)
        && connection.ClientId == ClientId && connection.DpopThumbprint == DpopThumbprint;

    /// <summary>
    /// The settings for judging only which keys and client ID connections were made with (<see cref="Made"/>), for a read
    /// that sends nothing: the thumbprint is memoised by stored text (<see cref="BankFeedKeys.PublishedDpopThumbprint"/>), so no
    /// private key is unprotected or imported. <see cref="Signing"/> is null and <see cref="Ready"/> false.
    /// </summary>
    public static async Task<BankFeedSetup> ReadForViewAsync(AppDbContext db, BankFeedKeys keys, CancellationToken ct)
    {
        var rows = await ReadRowsAsync(db, ct);
        return new BankFeedSetup(null, keys.PublishedDpopThumbprint(rows.Get(BankFeedSettingKeys.ClientKey), rows.Get(BankFeedSettingKeys.DpopKey)),
            rows.Get(BankFeedSettingKeys.ClientId) ?? "", rows.Get(BankFeedSettingKeys.AppId) ?? "");
    }

    private sealed record Rows(List<Setting> All)
    {
        public string? Get(string key) => All.SingleOrDefault(r => r.Key == key)?.Value;
    }

    private static async Task<Rows> ReadRowsAsync(AppDbContext db, CancellationToken ct) => new(await db.Set<Setting>().AsNoTracking()
        .Where(s => s.Key == BankFeedSettingKeys.ClientKey || s.Key == BankFeedSettingKeys.DpopKey
            || s.Key == BankFeedSettingKeys.ClientId || s.Key == BankFeedSettingKeys.AppId)
        .ToListAsync(ct));

    public static async Task<BankFeedSetup> ReadAsync(AppDbContext db, BankFeedKeys keys, CancellationToken ct)
    {
        var rows = await ReadRowsAsync(db, ct);
        return new BankFeedSetup(keys.LoadSigning(rows.Get(BankFeedSettingKeys.ClientKey), rows.Get(BankFeedSettingKeys.DpopKey)), null,
            rows.Get(BankFeedSettingKeys.ClientId) ?? "", rows.Get(BankFeedSettingKeys.AppId) ?? "");
    }

    public void Dispose() => Signing?.Dispose();
}

/// <summary>
/// Connecting a bank (docs/SPEC.md 4.18): Connect pushes the authorisation request and keeps a one-time attempt
/// (<see cref="BankFeedStart"/>); the callback checks the state and the issuer and exchanges the code; the consent return
/// confirms a grant openfeed gave after the exchange. The two browser routes check admin themselves and answer every refusal
/// with a redirect carrying a fixed code, never by throwing. Each write is one save, except the callback (a named exception):
/// it claims the state in a save of its own before the code is sent, so a second load of the same address never sends the
/// code twice, then saves the connection. No token is ever logged, returned or put in an address. The code and the state
/// arrive in the callback's query and the consent handle in the consent-return path, the addresses openfeed redirects to;
/// the request log writes no query string and masks the handle (<see cref="Logging.RequestLog.MaskedSegments"/>).
/// </summary>
public static class BankFeedConnectEndpoints
{
    public const string NotSetUpCode = "bank_feed_not_set_up";
    public const string ReturnInvalidCode = "bank_feed_return_invalid";
    public const string UnreachableCode = "bank_feed_unreachable";
    public const string BusyCode = "bank_feed_busy";
    public const string NeedsHttpsCode = "bank_feed_needs_https";

    public const string NotSetUpText = "Set up the bank feed in Settings first.";
    public const string ReturnInvalidText = "Return to a page of this budget.";
    public const string UnreachableText = "openfeed did not answer. Try again in a few minutes.";
    public const string BusyText = "This bank feed is already being updated.";
    public const string NeedsHttpsText = "Connecting a bank needs the app to be reached over https.";

    /// <summary>The codes a refused browser route returns with, as <c>?bankFeedError=</c>.</summary>
    public const string StateInvalid = "state_invalid";
    public const string IssuerMismatch = "issuer_mismatch";
    public const string ExchangeFailed = "exchange_failed";
    public const string Declined = "declined";
    public const string NotAdmin = "not_admin";

    /// <summary>The consent return's refresh token is no longer accepted (<c>invalid_grant</c>): connecting again is the way on.</summary>
    public const string ReconnectNeeded = "reconnect_needed";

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
        // As single sign-on judges it: plain HTTP (after forwarded headers) is refused unless the host is loopback.
        if (OidcSetup.NeedsHttps(http.Request)) return Refuse(logger, by, StatusCodes.Status409Conflict, NeedsHttpsText, NeedsHttpsCode);
        using var setup = await BankFeedSetup.ReadAsync(db, keys, ct);
        if (!setup.Ready) return Refuse(logger, by, StatusCodes.Status409Conflict, NotSetUpText, NotSetUpCode);
        if (!BankFeedReturn.IsInBudget(body.ReturnTo, budgetId)) return Refuse(logger, by, StatusCodes.Status400BadRequest, ReturnInvalidText, ReturnInvalidCode);
        if (by is not { } userId) return Results.Unauthorized();

        var now = Timestamps.ToMicroseconds(time.GetUtcNow());
        var start = new BankFeedStart { Id = Handle(), UserId = userId, ReturnTo = body.ReturnTo!, CodeVerifier = Handle(), Nonce = Handle(), CreatedAt = now };
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(start.CodeVerifier)));
        var pushed = await client.PushAsync(setup.Signing!, setup.ClientId, CallbackUri(http, budgetId), challenge, start.Id, start.Nonce, ct);
        if (pushed.Value is not { } address) return Refuse(logger, by, StatusCodes.Status502BadGateway, UnreachableText, UnreachableCode);

        // Housekeeping in the same save, best effort: attempts past their life, and connections left waiting for consent an
        // hour. Compared in memory (sqlite cannot compare DateTimeOffset in SQL); a budget holds few of either. If another
        // request removed or changed one meanwhile (a callback claiming an expired state, a pull), the attempt is saved alone
        // and the rest waits for the next connect. No transaction is open around either save.
        db.RemoveRange((await db.Set<BankFeedStart>().ToListAsync(ct)).Where(s => s.ExpiredAt(now)));
        db.RemoveRange((await db.Set<BankConnection>().Where(c => c.State == BankConnectionState.AwaitingConsent).ToListAsync(ct))
            .Where(c => now - c.StateSince >= ConsentWait));
        db.Add(start);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException e)
        {
            AppEvents.BankFeedSaveLost(logger, e.GetType().Name);
            foreach (var removal in db.ChangeTracker.Entries().Where(entry => entry.State == EntityState.Deleted).ToList()) removal.State = EntityState.Detached;
            await db.SaveChangesAsync(ct);
        }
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

        // Claim the state in a save of its own, before anything is sent: whatever follows, it is used. A request that loses
        // this save to another load of the same address answers state_invalid and sends nothing. After the claim the start
        // row stays gone, whatever fails: the person starts again.
        var now = Timestamps.ToMicroseconds(time.GetUtcNow());
        db.Remove(start);
        if (await SaveAsync(db, logger, StateInvalid, ct) is { } claimed) return Back(http, logger, by, accounts, claimed);
        var back = start.ReturnTo;
        if (start.ExpiredAt(now)) return Back(http, logger, by, back, StateInvalid);
        if (!IsIssuer(One(query, "iss"), options)) return Back(http, logger, by, back, IssuerMismatch);
        if (One(query, "code") is not { } code) return Back(http, logger, by, back, query.ContainsKey("error") ? Declined : ExchangeFailed);

        using var setup = await BankFeedSetup.ReadAsync(db, keys, ct);
        if (!setup.Ready) return Back(http, logger, by, back, ExchangeFailed);
        // From the exchange through the save nothing takes the caller's cancellation: once openfeed has answered, the refresh
        // token it gave is the one that works, and it is kept whatever the browser does (the client has its own time limit).
        ct.ThrowIfCancellationRequested();
        var exchanged = await client.ExchangeAsync(setup.Signing!, setup.ClientId, code, start.CodeVerifier, CallbackUri(http, budgetId), CancellationToken.None);
        if (exchanged.Value is not { RefreshToken: { } refreshToken } token) return Back(http, logger, by, back, ExchangeFailed);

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
            if (await SaveAsync(db, logger, ExchangeFailed, CancellationToken.None) is { } failed) return Back(http, logger, by, back, failed);
            AppEvents.BankFeedConsentAwaited(logger, waiting.Id, by);
            var consentReturn = $"{Origin(http)}/api/budgets/{budgetId}/bank-feed/consent-return/{waiting.ConsentHandle}";
            return Results.Redirect(options.Consent.AbsoluteUri + "?appId=" + Uri.EscapeDataString(setup.AppId)
                + "&redirectUri=" + Uri.EscapeDataString(consentReturn));
        }

        if (!BankFeedIds.IsGrantId(token.GrantId)) return Back(http, logger, by, back, ExchangeFailed);
        var connection = await KeepWorkingAsync(db, tokens, setup, token.GrantId, refreshToken, by.Value, now, except: null, CancellationToken.None);
        if (await SaveAsync(db, logger, ExchangeFailed, CancellationToken.None) is { } clash) return Back(http, logger, by, back, clash);
        AppEvents.BankFeedConnected(logger, connection.Id, by);
        return Results.Redirect(http.Request.PathBase + BankFeedReturn.With(back, "bankFeed=connected"));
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
        // A handle no waiting connection holds was claimed by a load still running (a reload), already used, or removed: the
        // page with no refusal code, since saying "nothing changed" could be false. Nothing is sent or removed.
        if (waiting is null) return Results.Redirect(http.Request.PathBase + accounts);
        if (by is null || waiting.CreatedByUserId != by) return Back(http, logger, by, accounts, Declined);
        var back = waiting.ConsentReturnTo ?? accounts;
        var now = Timestamps.ToMicroseconds(time.GetUtcNow());

        // Anything but a confirmed grant ends the attempt: the waiting connection is removed in this request's one save (its
        // Revision held, so a load that claimed it meanwhile makes the removal a lost save, and nothing is removed).
        var query = http.Request.Query;
        var grantId = One(query, "grantId");
        if (now - waiting.StateSince >= ConsentWait || One(query, "consented") != "true" || grantId is null || !BankFeedIds.IsGrantId(grantId))
            return await DeclineAsync(ct);
        using var setup = await BankFeedSetup.ReadAsync(db, keys, ct);
        if (!setup.Made(waiting) || tokens.Unprotect(waiting.RefreshTokenProtected) is not { } stored) return await DeclineAsync(ct);

        // Claim the connection in a save of its own before anything is sent, as the callback claims its state: the handle is
        // cleared and the Revision raised. A second load of the same address (a double click) that read the connection before
        // this save loses it and goes back to the page having sent and removed nothing; one that reads after it finds no
        // connection for the handle (declined, nothing touched).
        waiting.ConsentHandle = null;
        waiting.SetState(BankConnectionState.AwaitingConsent, now);
        if (await SaveAsync(db, logger, Declined, ct) is not null)
            return Results.Redirect(http.Request.PathBase + back);

        // As the callback's exchange: from the refresh through the save, no cancellation (a rotated token must be kept).
        var refreshed = await client.RefreshAsync(setup.Signing!, setup.ClientId, stored, CancellationToken.None);
        if (refreshed.Outcome is OpenfeedOutcome.Transient or OpenfeedOutcome.TooMuch)
        {
            // No answer, or one that says nothing about the grant: the connection stays waiting for consent, its handle put
            // back and its refresh token as it was, so loading the same address again before the hour is out finishes it.
            waiting.ConsentHandle = handle;
            waiting.SetState(BankConnectionState.AwaitingConsent, now);
            if (await SaveAsync(db, logger, ExchangeFailed, CancellationToken.None) is { } lost) return Back(http, logger, by, back, lost);
            return Back(http, logger, by, back, ExchangeFailed);
        }
        if (refreshed.Outcome == OpenfeedOutcome.Unauthorised)
        {
            // invalid_grant: the stored refresh token is spent (a lost answer to a refresh that rotated it, for one). The
            // waiting connection can never finish, so it is removed, and the words say to connect again, not that the person
            // declined.
            db.Remove(waiting);
            if (await SaveAsync(db, logger, Declined, CancellationToken.None) is { } failed) return Back(http, logger, by, back, failed);
            return Back(http, logger, by, back, ReconnectNeeded);
        }
        if (refreshed.Value is not { GrantId: { } confirmed } token || !string.Equals(confirmed, grantId, StringComparison.OrdinalIgnoreCase))
            return await DeclineAsync(CancellationToken.None);

        // A refresh that rotated the refresh token gives the new one, which is the one kept.
        var connection = await KeepWorkingAsync(db, tokens, setup, grantId, token.RefreshToken ?? stored, by.Value, now, except: waiting, CancellationToken.None);
        if (await SaveAsync(db, logger, Declined, CancellationToken.None) is { } clash) return Back(http, logger, by, back, clash);
        AppEvents.BankFeedConnected(logger, connection.Id, by);
        return Results.Redirect(http.Request.PathBase + BankFeedReturn.With(back, "bankFeed=connected"));

        async Task<IResult> DeclineAsync(CancellationToken token)
        {
            db.Remove(waiting);
            if (await SaveAsync(db, logger, Declined, token) is { } failed) return Back(http, logger, by, back, failed);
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

    /// <summary>
    /// A save of a browser route; a lost race is a refusal code, never a throw. A row changed or removed meanwhile (the state
    /// claimed by another load, a connection removed or written by another request) gives <paramref name="lost"/>; another
    /// request saving the same grant first gives <c>exchange_failed</c>. Either is logged by the exception's type name only.
    /// Any other failure is not a race and is thrown.
    /// </summary>
    private static async Task<string?> SaveAsync(AppDbContext db, ILogger logger, string lost, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateConcurrencyException e)
        {
            AppEvents.BankFeedSaveLost(logger, e.GetType().Name);
            return lost;
        }
        catch (DbUpdateException e) when (IsGrantClash(e))
        {
            AppEvents.BankFeedSaveLost(logger, e.GetType().Name);
            return ExchangeFailed;
        }
    }

    /// <summary>
    /// True when the one-grant-per-budget index refused the save. Postgres names the index (SQLSTATE 23505); sqlite names the
    /// columns in its message. The whole chain of inner exceptions is searched.
    /// </summary>
    private static bool IsGrantClash(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException { SqlState: "23505", ConstraintName: BankConnectionConfiguration.GrantIndex }) return true;
            if (e is Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 2067 } sqlite
                && sqlite.Message.Contains("BankConnections.BudgetId, BankConnections.GrantId", StringComparison.Ordinal)) return true;
        }
        return false;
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

    /// <summary>The callback address, built from the request as the key address is.</summary>
    private static Uri CallbackUri(HttpContext http, Guid budgetId) => new($"{Origin(http)}/api/budgets/{budgetId}/bank-feed/callback");

    /// <summary>32 random bytes, base64url (43 characters).</summary>
    private static string Handle() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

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
            return Results.Problem(title: "Forbidden", detail: "Only an administrator can manage bank feeds.", statusCode: StatusCodes.Status403Forbidden);
        return await next(context);
    }
}
