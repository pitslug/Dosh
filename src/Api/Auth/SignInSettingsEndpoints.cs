using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>
/// The admin-only sign-in settings endpoints (docs/SPEC.md 4.1a): <c>GET</c> and <c>PUT /auth/settings</c>, and
/// <c>POST /auth/settings/test</c>. The environment wins over the database, the client secret is write-only,
/// sensitive changes need a fresh sign-in, and the no-lock-out rules are checked against effective values.
/// </summary>
public static class SignInSettingsEndpoints
{
    public const string AutoCreateWarning =
        "Automatic account creation is on: anyone the provider lets use this client will get an account here.";

    public sealed record OidcSettingsResponse(
        SettingValue<string?> Issuer, SettingValue<string?> ClientId, SettingValue<string> Scopes, SettingValue<string> Label,
        SettingValue<bool> AutoCreate, bool SecretSet, bool SecretFromEnvironment, string CallbackUrl, int LinkedUsers);

    /// <summary>
    /// <c>iconUrl</c> is the single sign-on button's icon address (4.1c), as in <c>GET /auth/config</c>. <c>version</c> is the
    /// settings version these values were read at; a <c>PUT</c> must send it back, and is refused with
    /// <see cref="SettingsChangedCode"/> if another save has moved it on since.
    /// </summary>
    public sealed record SettingsResponse(SettingValue<bool> PasswordEnabled, OidcSettingsResponse Oidc, bool KeysInDataDir, IReadOnlyList<string> Warnings, string? IconUrl,
        int Version);

    /// <summary>The problem code of a save made from settings someone else has saved over since they were read.</summary>
    public const string SettingsChangedCode = "settings_changed";

    public sealed record TestRequest(string? Issuer);

    public static void Map(IEndpointRouteBuilder api)
    {
        var settings = api.MapGroup("/auth/settings").RequireAuthorization(AuthNames.AdminPolicy);
        settings.MapGet("", GetAsync);
        settings.MapPut("", PutAsync);
        settings.MapPost("/test", TestAsync);
    }

    private static async Task<SettingsResponse> GetAsync(HttpContext http, SignInSettingsService settings, KeyStorageStatus keys, AppDbContext db, CancellationToken ct) =>
        await BuildResponseAsync(http, settings.Current, keys, db, ct);

    /// <summary>
    /// Fetches the issuer's discovery document. Limited by its own <see cref="ProbeThrottle"/> (docs/SPEC.md 4.1d), reserved
    /// before any request and never given back: the call can tell whether a private host and port answer.
    /// </summary>
    private static async Task<IResult> TestAsync(TestRequest body, HttpContext http, OidcDiscoveryProbe probe, ProbeThrottle throttle,
        ILogger<SignInSettingsService> logger, CancellationToken ct)
    {
        if (!throttle.TryReserve())
        {
            AppEvents.ProviderTestThrottled(AppEvents.Logger(http, AppEvents.SignInCategory), AuthPrincipal.UserId(http.User));
            return AuthEndpoints.Problem(StatusCodes.Status429TooManyRequests, "Too many tests", "Too many provider tests. Wait a few minutes and try again.");
        }
        var result = await probe.CheckAsync(body.Issuer?.Trim(), ct);
        logger.LogInformation("User {UserId} tested a sign-in provider address (ok: {Ok}).", AuthPrincipal.UserId(http.User), result.Ok);
        return Results.Ok(new { ok = result.Ok, detail = result.Detail });
    }

    private static async Task<IResult> PutAsync(HttpContext http, AppDbContext db, SignInSettingsService settings, OidcSchemeManager schemes,
        KeyStorageStatus keys, FreshSignIn fresh, OidcDiscoveryProbe probe, ILogger<SignInSettingsService> logger, CancellationToken ct)
    {
        var (change, parseError) = await SettingsChange.ReadAsync(http.Request, ct);
        if (change is null) return Bad(parseError!);

        var acting = AuthPrincipal.UserId(http.User) is { } actingId ? await db.Set<User>().SingleOrDefaultAsync(u => u.Id == actingId, ct) : null;
        if (acting is null) return Results.Unauthorized();

        var current = settings.Current;

        // 0. The form must have been read at the version in force: a form left open while another admin saved would
        // otherwise overwrite their change. Checked first, so a stale form is told to reload whatever it sends.
        if (change.Version != current.Version) return SettingsChangedMeanwhile();

        // 1. A field fixed by the environment cannot be changed here.
        foreach (var (name, present, fromEnvironment) in new[]
        {
            ("Password sign-in", change.PasswordEnabled.Present, current.PasswordEnabled.FromEnvironment),
            ("The issuer", change.Issuer.Present, current.Issuer.FromEnvironment),
            ("The client id", change.ClientId.Present, current.ClientId.FromEnvironment),
            ("The client secret", change.ClientSecret.Present, current.SecretFromEnvironment),
            ("The scopes", change.Scopes.Present, current.Scopes.FromEnvironment),
            ("The button label", change.Label.Present, current.Label.FromEnvironment),
            ("Automatic account creation", change.AutoCreate.Present, current.AutoCreate.FromEnvironment),
        })
        {
            if (present && fromEnvironment)
                return Conflict($"{name} is set by the server's environment and cannot be changed here.");
        }

        // 2. Check each value sent.
        if (change.Issuer is { Present: true, Value: { } issuerValue } && OutboundHttp.ValidateIssuer(issuerValue) is { } issuerError) return Bad(issuerError);
        if (change.ClientId.Value is { } id && (id.Length > 200 || id.Any(char.IsControl))) return Bad("Use a client id of at most 200 characters.");
        if (change.ClientSecret.Value is { } s && (s.Length > 1000 || s.Any(char.IsControl))) return Bad("Use a client secret of at most 1,000 characters.");
        if (change.Scopes.Value is { } sc && (sc.Length > 500 || sc.Any(c => c < '!' && c != ' ' || c > '~' || c is '"' or '\\')))
            return Bad("Scopes are words separated by spaces, using plain letters, digits and punctuation.");
        if (change.Label.Value is { } l && (l.Length > 60 || l.Any(char.IsControl))) return Bad("Use a button label of at most 60 characters.");

        // 3. Work out what actually changes. Values are what the database will hold; null removes the row.
        var issuer = change.Issuer.Present ? change.Issuer.Value : current.Issuer.Value;
        var clientId = change.ClientId.Present ? change.ClientId.Value : current.ClientId.Value;
        var passwordOn = change.PasswordEnabled.Present ? change.PasswordEnabled.Value ?? true : current.PasswordEnabled.Value;
        var autoCreate = change.AutoCreate.Present ? change.AutoCreate.Value ?? false : current.AutoCreate.Value;

        var issuerChanged = change.Issuer.Present && !string.Equals(issuer, current.Issuer.Value, StringComparison.Ordinal);
        var clientIdChanged = change.ClientId.Present && !string.Equals(clientId, current.ClientId.Value, StringComparison.Ordinal);
        var newSecret = change.ClientSecret.Value;
        var secretChanged = change.ClientSecret.Present && (newSecret is not null || current.SecretSet || current.SecretUnreadable);
        var storedSecretExists = !current.SecretFromEnvironment && (current.SecretSet || current.SecretUnreadable);
        var secretClearedByIssuer = issuerChanged && !change.ClientSecret.Present && storedSecretExists;
        var passwordChanged = passwordOn != current.PasswordEnabled.Value;
        var autoCreateChanged = autoCreate != current.AutoCreate.Value;
        var scopesChanged = change.Scopes.Present && (change.Scopes.Value ?? SignInSnapshot.DefaultScopes) != current.Scopes.Value;
        var labelChanged = change.Label.Present && (change.Label.Value ?? SignInSnapshot.DefaultLabel) != current.Label.Value;

        var changed = new List<string>();
        if (passwordChanged) changed.Add("passwordEnabled");
        if (issuerChanged) changed.Add("issuer");
        if (clientIdChanged) changed.Add("clientId");
        if (secretChanged) changed.Add("clientSecret");
        else if (secretClearedByIssuer) changed.Add("clientSecret (cleared because the issuer changed)");
        if (scopesChanged) changed.Add("scopes");
        if (labelChanged) changed.Add("label");
        if (autoCreateChanged) changed.Add("autoCreate");
        if (changed.Count == 0) return Results.Ok(await BuildResponseAsync(http, current, keys, db, ct));

        // 4. No lock-out. Every rule reads effective values, environment first. Checked before the fresh sign-in,
        // so a change that could never be made does not cost a password attempt.
        var oidcOn = !string.IsNullOrWhiteSpace(issuer) && !string.IsNullOrWhiteSpace(clientId);
        if (issuerChanged && current.SecretFromEnvironment)
            return Conflict("The client secret is set by the server's environment, so the issuer must be changed there too.");
        if (!current.PasswordEnabled.Value && (issuerChanged || clientIdChanged || secretChanged))
            return Conflict("While password sign-in is off, the issuer, client id and secret cannot be changed. Turn password sign-in on first.");
        if (passwordChanged && !passwordOn)
        {
            if (!oidcOn) return Conflict("Password sign-in cannot be turned off until single sign-on is set up.");
            if (!keys.KeysInDataDir) return Conflict("Password sign-in cannot be turned off while the signing keys are not being kept in the data folder.");
            if (acting.OidcSubject is null || !string.Equals(acting.OidcIssuer, issuer, StringComparison.Ordinal))
                return Conflict("Connect your own account to single sign-on before turning password sign-in off.");
        }
        // The admin making the change must keep a way in: replacing or clearing the issuer, or clearing the client
        // id, ends the link they may be relying on.
        var actingLosesLink = current.OidcEnabled && current.HasCurrentLink(acting) && (issuerChanged || (clientIdChanged && clientId is null));
        if (actingLosesLink && !(passwordOn && acting.PasswordHash is not null))
            return Conflict("This change would leave you no way to sign in, because your only way in is your single sign-on link. Set a password for your own account first.");
        if (newSecret is not null && !keys.KeysInDataDir)
            return Conflict("A client secret cannot be stored while the signing keys are not being kept in the data folder: it could not be read back after a restart.");

        // 5. Changes to who the app trusts need a fresh sign-in in this request.
        if (passwordChanged || issuerChanged || clientIdChanged || secretChanged || autoCreateChanged)
        {
            if (await fresh.RequireAsync(http, acting, current, FreshStrength.Fresh, change.CurrentPassword, ct) is { } refused) return refused;
        }

        // 6. The issuer is pinned: its discovery document must name exactly this issuer.
        if (oidcOn && (issuerChanged || clientIdChanged || !current.OidcEnabled))
        {
            var check = await probe.CheckAsync(issuer, ct);
            if (!check.Ok) return Bad(check.Detail);
        }

        // 7. Save everything, and end the sessions this change takes away, in one transaction.
        var sessionsEnded = 0;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            // Claim the next settings version first. If another save got there since this request read the
            // settings, nothing is written: its view (and any secret meant for its issuer) is out of date.
            if (!await ClaimNextVersionAsync(db, current.Version, ct))
            {
                await tx.RollbackAsync(ct);
                // The settings in memory may be stale (a save committed and its reload failed): read them again and
                // re-apply the scheme, as the callback does, so the next read gives the version in force.
                OidcSetup.ReloadSettings(http.RequestServices);
                return SettingsChangedMeanwhile();
            }

            if (change.PasswordEnabled.Present) await SetRowAsync(db, AuthSettingKeys.PasswordEnabled, change.PasswordEnabled.Value is { } p ? Bool(p) : null, ct);
            if (change.Issuer.Present) await SetRowAsync(db, AuthSettingKeys.OidcIssuer, issuer, ct);
            if (change.ClientId.Present) await SetRowAsync(db, AuthSettingKeys.OidcClientId, clientId, ct);
            if (change.ClientSecret.Present || secretClearedByIssuer)
            {
                await SetRowAsync(db, AuthSettingKeys.OidcClientSecret, newSecret is null ? null : settings.SecretProtector.Protect(newSecret), ct);
                // Record which issuer the secret is for; it is never used with any other.
                await SetRowAsync(db, AuthSettingKeys.OidcClientSecretIssuer, newSecret is null ? null : issuer ?? "", ct);
            }
            if (change.Scopes.Present) await SetRowAsync(db, AuthSettingKeys.OidcScopes, change.Scopes.Value, ct);
            if (change.Label.Present) await SetRowAsync(db, AuthSettingKeys.OidcLabel, change.Label.Value, ct);
            if (change.AutoCreate.Present) await SetRowAsync(db, AuthSettingKeys.OidcAutoCreate, change.AutoCreate.Value is { } a ? Bool(a) : null, ct);


            if (issuerChanged && current.Issuer.Value is { } oldIssuer)
            {
                // Links under the old issuer stay but stop matching. Whoever could only get in that way is signed out.
                var linked = await db.Set<User>().Where(u => u.OidcIssuer == oldIssuer && u.OidcSubject != null).ToListAsync(ct);
                foreach (var user in linked.Where(u => !(passwordOn && u.PasswordHash is not null)))
                {
                    user.EndAllSessions();
                    sessionsEnded++;
                }
            }

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException ex) when (User.ClashedOnAUser(ex))
            {
                await tx.RollbackAsync(ct);
                return Conflict("Someone's password was changed while you were saving. Nothing was saved; try again.");
            }
            catch (DbUpdateException ex) when (!Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(ex))
            {
                await tx.RollbackAsync(ct);
                return SettingsChangedMeanwhile();
            }
            await tx.CommitAsync(ct);
        }

        var updated = schemes.ReloadAndApply(settings);
        logger.LogInformation("Sign-in settings changed by user {UserId}: {Fields}. Sessions ended: {SessionsEnded}.",
            acting.Id, string.Join(", ", changed), sessionsEnded);

        return Results.Ok(await BuildResponseAsync(http, updated, keys, db, ct));
    }

    internal static async Task<SettingsResponse> BuildResponseAsync(HttpContext http, SignInSnapshot s, KeyStorageStatus keys, AppDbContext db, CancellationToken ct)
    {
        var issuer = s.Issuer.Value;
        var linked = issuer is null ? 0 : await db.Set<User>().CountAsync(u => u.OidcIssuer == issuer && u.OidcSubject != null, ct);
        var callback = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}{AuthNames.OidcCallbackPath}";
        var warnings = new List<string>();
        if (s.AutoCreate.Value) warnings.Add(AutoCreateWarning);
        if (OidcSetup.NeedsHttps(http.Request)) warnings.Add(OidcSetup.NeedsHttpsDetail);
        return new SettingsResponse(s.PasswordEnabled,
            new OidcSettingsResponse(s.Issuer, s.ClientId, s.Scopes, s.Label, s.AutoCreate, s.SecretSet, s.SecretFromEnvironment, callback, linked),
            keys.KeysInDataDir, warnings, await SignInIconEndpoints.UrlAsync(db, ct), s.Version);
    }

    private static async Task SetRowAsync(AppDbContext db, string key, string? value, CancellationToken ct)
    {
        var row = await db.Set<Setting>().SingleOrDefaultAsync(r => r.Key == key, ct);
        if (value is null)
        {
            if (row is not null) db.Remove(row);
        }
        else if (row is null) db.Add(new Setting { Key = key, Value = value });
        else row.Value = value;
    }

    /// <summary>
    /// Moves the stored settings version from <paramref name="expected"/> to the next one, in the caller's
    /// transaction. A conditional update, so of two concurrent saves that read the same version only one succeeds.
    /// </summary>
    private static async Task<bool> ClaimNextVersionAsync(AppDbContext db, int expected, CancellationToken ct)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var next = (expected + 1).ToString(inv);
        // The row always exists (the migration and start-up seed it), so this is the one write: a conditional update.
        var old = expected.ToString(inv);
        var updated = await db.Set<Setting>()
            .Where(s => s.Key == AuthSettingKeys.SettingsVersion && s.Value == old)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Value, next), ct);
        return updated == 1;
    }

    private static IResult SettingsChangedMeanwhile() =>
        Results.Problem(title: "Cannot change that", statusCode: StatusCodes.Status409Conflict,
            detail: "The sign-in settings were changed by someone else while you were editing them. Reload and try again.",
            extensions: new Dictionary<string, object?> { ["code"] = SettingsChangedCode });

    private static string Bool(bool value) => value ? "true" : "false";

    private static IResult Bad(string detail) => AuthEndpoints.Problem(StatusCodes.Status400BadRequest, "Check the settings", detail);

    private static IResult Conflict(string detail) => AuthEndpoints.Problem(StatusCodes.Status409Conflict, "Cannot change that", detail);
}

/// <summary>One field of a PUT body: whether it was sent, and its value (null means "clear it").</summary>
public readonly record struct Sent<T>(bool Present, T? Value);

/// <summary>
/// A <c>PUT /auth/settings</c> body. Remembers which fields were sent, because a missing field means "leave it"
/// and <c>null</c> (or an empty string) means "clear it here", which falls back to the default.
/// </summary>
public sealed class SettingsChange
{
    public string? CurrentPassword { get; private init; }

    /// <summary>The settings version the form was read at (<c>GET /auth/settings</c>'s <c>version</c>). Required.</summary>
    public int Version { get; private init; }

    public Sent<bool?> PasswordEnabled { get; private init; }
    public Sent<string?> Issuer { get; private init; }
    public Sent<string?> ClientId { get; private init; }
    public Sent<string?> ClientSecret { get; private init; }
    public Sent<string?> Scopes { get; private init; }
    public Sent<string?> Label { get; private init; }
    public Sent<bool?> AutoCreate { get; private init; }

    public static async Task<(SettingsChange? Change, string? Error)> ReadAsync(HttpRequest request, CancellationToken ct)
    {
        JsonObject? body;
        try
        {
            body = await JsonNode.ParseAsync(request.Body, cancellationToken: ct) as JsonObject;
        }
        catch (JsonException)
        {
            body = null;
        }
        if (body is null) return (null, "The request body must be a JSON object.");

        var oidc = body["oidc"];
        if (oidc is not null and not JsonObject) return (null, "The field oidc must be an object.");
        var o = oidc as JsonObject;

        try
        {
            return (new SettingsChange
            {
                CurrentPassword = body.TryGetPropertyValue("currentPassword", out var pw) ? AsString(pw, "currentPassword", trim: false) : null,
                Version = VersionOf(body),
                PasswordEnabled = Bool(body, "passwordEnabled"),
                Issuer = Text(o, "issuer"),
                ClientId = Text(o, "clientId"),
                ClientSecret = Text(o, "clientSecret", trim: false),
                Scopes = Text(o, "scopes"),
                Label = Text(o, "label"),
                AutoCreate = Bool(o, "autoCreate"),
            }, null);
        }
        catch (FormatException ex)
        {
            return (null, ex.Message);
        }
    }

    private static Sent<string?> Text(JsonObject? obj, string name, bool trim = true)
    {
        if (obj is null || !obj.TryGetPropertyValue(name, out var node)) return new(false, null);
        var value = AsString(node, name, trim);
        return new(true, string.IsNullOrWhiteSpace(value) ? null : value);
    }

    public const string VersionDetail = "The field version must be the whole number the settings were read with.";

    private static int VersionOf(JsonObject body) =>
        body["version"] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<int>(out var version) && version >= 0
            ? version
            : throw new FormatException(VersionDetail);

    private static Sent<bool?> Bool(JsonObject? obj, string name)
    {
        if (obj is null || !obj.TryGetPropertyValue(name, out var node)) return new(false, null);
        if (node is null) return new(true, null);
        if (node is JsonValue v && v.TryGetValue<bool>(out var b)) return new(true, b);
        throw new FormatException($"The field {name} must be true, false or null.");
    }

    private static string? AsString(JsonNode? node, string name, bool trim)
    {
        if (node is null) return null;
        string? s;
        try
        {
            if (node is not JsonValue v || !v.TryGetValue(out s)) s = null;
        }
        catch (InvalidOperationException)
        {
            s = null; // text no string can carry (a lone surrogate escape): not text
        }
        if (s is not null) return trim ? s.Trim() : s;
        throw new FormatException($"The field {name} must be text or null.");
    }
}
