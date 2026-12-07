using System.Globalization;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// The admin bank feed API (docs/SPEC.md 4.17 and 4.18 "Set-up"): <c>GET /api/bank-feed</c>, <c>PUT /api/bank-feed/operator</c>,
/// <c>POST /api/bank-feed/keys</c> and <c>PUT /api/bank-feed/app</c>. Each reads the six rows itself in one tracked query (never <see cref="BankFeedKeys"/>'s
/// memo), judges that read, and writes with the <c>Value</c> concurrency tokens it read, in one save. Making or replacing
/// keys changes who the app trusts at openfeed, so it needs a fresh sign-in, checked after the cheaper refusals.
/// </summary>
public static class BankFeedEndpoints
{
    public const string OperatorInvalidCode = "operator_invalid";
    public const string ChangedCode = "bank_feed_changed";
    public const string KeysExistCode = "bank_feed_keys_exist";
    public const string KeysNotKeptCode = "bank_feed_keys_not_kept";
    public const string AppInvalidCode = "bank_feed_app_invalid";

    public const string ChangedText = "Bank feed settings were changed in the meantime. Reload and try again.";
    public const string KeysExistText =
        "Bank feed keys already exist. Replacing them stops any bank connection made with the old ones until it is made again.";
    public const string KeysNotKeptText =
        "Bank feed keys cannot be made while the signing keys are not being kept in the data directory: they could not be read back after a restart. Set DATA_DIR to a kept volume first.";
    public const string KeysUnreadableText = "The bank feed keys can no longer be read. Set it up again.";

    public const string MissingText = "Send both the name and the contact email. To clear them, send both empty.";
    public const string BothOrNeitherText = "Fill in both the name and the contact email, or clear both.";
    public const string NameTooLongText = "Use a name of at most 100 characters.";
    public const string NameCharactersText = "The name cannot hold control or formatting characters.";
    public const string ContactTooLongText = "Use a contact email of at most 254 characters.";
    public const string ContactShapeText = "The contact must be an email address, such as alex@example.net.";

    public const string AppMissingText = "Send both the client ID and the App ID. To clear them, send both empty.";
    public const string AppShapeText =
        "The client ID starts with app- and the App ID is the plain ID openfeed showed beside it. Copy both from openfeed's developer portal.";

    public const int MaxNameLength = 100;
    public const int MaxContactLength = 254;

    /// <summary>
    /// What the GET, and every write, answers. <c>keys</c> is <c>none</c>, <c>ready</c> or <c>unreadable</c>. The two
    /// addresses are built from the request (scheme, host, path base) for the admin to copy; the server never stores or
    /// uses them. The three texts are the server's words, so the client keeps no copy. <c>clientId</c> and <c>appId</c> are
    /// <c>""</c> when not stored; <c>connectReady</c> is true only with the keys <c>ready</c> and both IDs stored.
    /// </summary>
    public sealed record BankFeedView(
        string OperatorName, string OperatorContact, bool PrivacyLive, string Keys, bool KeysInDataDir,
        string PrivacyUrl, string JwksUrl, string? AddressWarning,
        string KeysExistQuestion, string KeysNotKeptText, string KeysUnreadableText,
        string ClientId, string AppId, bool ConnectReady);

    public sealed record OperatorRequest(string? OperatorName, string? OperatorContact);

    public sealed record KeysRequest(bool Replace, string? CurrentPassword);

    public sealed record AppRequest(string? ClientId, string? AppId);

    public static void Map(IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/bank-feed").RequireAuthorization(AuthNames.AdminPolicy);
        group.MapGet("", GetAsync);
        group.MapPut("/operator", PutOperatorAsync);
        group.MapPost("/keys", PostKeysAsync);
        group.MapPut("/app", PutAppAsync);
    }

    private static async Task<BankFeedView> GetAsync(HttpContext http, AppDbContext db, BankFeedKeys keys, KeyStorageStatus storage, CancellationToken ct) =>
        View(http, await ReadRowsAsync(db, ct), keys, storage);

    private static async Task<IResult> PutOperatorAsync(OperatorRequest body, HttpContext http, AppDbContext db, BankFeedKeys keys,
        KeyStorageStatus storage, CancellationToken ct)
    {
        if (OperatorRefusal(body.OperatorName, body.OperatorContact) is { } refusal)
            return Problem(StatusCodes.Status400BadRequest, "Check the details", refusal, OperatorInvalidCode);
        var name = body.OperatorName!.Trim();
        var contact = body.OperatorContact!.Trim();

        var rows = await ReadRowsAsync(db, ct);
        var changed = Set(db, rows, BankFeedSettingKeys.OperatorName, name.Length == 0 ? null : name);
        changed |= Set(db, rows, BankFeedSettingKeys.OperatorContact, contact.Length == 0 ? null : contact);
        if (changed)
        {
            if (await SaveAsync(db, ct) is { } clash) return clash;
            AppEvents.BankFeedOperatorChanged(AppEvents.Logger(http, AppEvents.BankFeedCategory), AuthPrincipal.UserId(http.User));
        }
        return Results.Ok(View(http, rows, keys, storage));
    }

    /// <summary>
    /// The app IDs openfeed's developer portal showed (docs/SPEC.md 4.18 "Set-up"). Both are required; trimmed and lower-cased;
    /// two empty values delete both rows; otherwise both must have their shapes. One save with the tokens of this read; a
    /// PUT that changes nothing saves nothing and logs nothing.
    /// </summary>
    private static async Task<IResult> PutAppAsync(AppRequest body, HttpContext http, AppDbContext db, BankFeedKeys keys, KeyStorageStatus storage,
        CancellationToken ct)
    {
        if (AppRefusal(body.ClientId, body.AppId) is { } refusal)
            return Problem(StatusCodes.Status400BadRequest, "Check the details", refusal, AppInvalidCode);
        var clientId = body.ClientId!.Trim().ToLowerInvariant();
        var appId = body.AppId!.Trim().ToLowerInvariant();

        var rows = await ReadRowsAsync(db, ct);
        var changed = Set(db, rows, BankFeedSettingKeys.ClientId, clientId.Length == 0 ? null : clientId);
        changed |= Set(db, rows, BankFeedSettingKeys.AppId, appId.Length == 0 ? null : appId);
        if (changed)
        {
            if (await SaveAsync(db, ct) is { } clash) return clash;
            AppEvents.BankFeedAppChanged(AppEvents.Logger(http, AppEvents.BankFeedCategory), AuthPrincipal.UserId(http.User));
        }
        return Results.Ok(View(http, rows, keys, storage));
    }

    /// <summary>The app IDs rule, on the values as sent: a missing value is refused (never read as a clear).</summary>
    public static string? AppRefusal(string? rawClientId, string? rawAppId)
    {
        if (rawClientId is null || rawAppId is null) return AppMissingText;
        var clientId = rawClientId.Trim().ToLowerInvariant();
        var appId = rawAppId.Trim().ToLowerInvariant();
        if (clientId.Length == 0 && appId.Length == 0) return null;
        return BankFeedIds.IsClientId(clientId) && BankFeedIds.IsAppId(appId) ? null : AppShapeText;
    }

    /// <summary>Checks in the plan's order (admin is the group's policy); nothing is saved before the last step.</summary>
    private static async Task<IResult> PostKeysAsync(KeysRequest body, HttpContext http, AppDbContext db, BankFeedKeys keys,
        KeyStorageStatus storage, FreshSignIn fresh, SignInSettingsService settings, CancellationToken ct)
    {
        // 2. The acting user's row: the fixed test admin, with none, is 401, as the other fresh-sign-in endpoints answer it.
        var acting = AuthPrincipal.UserId(http.User) is { } actingId
            ? await db.Set<User>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == actingId, ct)
            : null;
        if (acting is null) return Results.Unauthorized();

        // 3. A key made while the Data Protection keys are not kept could not be read after a restart.
        if (!storage.KeysInDataDir) return Problem(StatusCodes.Status409Conflict, "Not allowed", KeysNotKeptText, KeysNotKeptCode);

        // 4. Existing readable keys are replaced only when asked.
        var rows = await ReadRowsAsync(db, ct);
        var pair = keys.Load(Value(rows, BankFeedSettingKeys.ClientKey), Value(rows, BankFeedSettingKeys.DpopKey));
        if (pair.State == BankFeedKeyState.Ready && !body.Replace)
            return Problem(StatusCodes.Status409Conflict, "Not allowed", KeysExistText, KeysExistCode);

        // 5. The keys are the instance's credential at openfeed.
        if (await fresh.RequireAsync(http, acting, settings.Current, body.CurrentPassword, ct) is { } refused) return refused;

        // 6. Both pairs, written with the tokens of step 4's read (or added), in one save.
        var replacing = Value(rows, BankFeedSettingKeys.ClientKey) is not null || Value(rows, BankFeedSettingKeys.DpopKey) is not null;
        var (client, dpop) = keys.Make();
        Set(db, rows, BankFeedSettingKeys.ClientKey, client);
        Set(db, rows, BankFeedSettingKeys.DpopKey, dpop);
        if (await SaveAsync(db, ct) is { } clash) return clash;

        var logger = AppEvents.Logger(http, AppEvents.BankFeedCategory);
        if (replacing) AppEvents.BankFeedKeysReplaced(logger, acting.Id);
        else AppEvents.BankFeedKeysCreated(logger, acting.Id);
        return Results.Ok(View(http, rows, keys, storage));
    }

    /// <summary>
    /// The operator rule, on the values as sent. A missing (null) value is refused, so a body that leaves a field out, or
    /// misspells one, never withdraws the notice; only two values that are empty once trimmed clear. Otherwise both are
    /// needed, the name is 1 to 100 characters, the contact is an email address of at most 254 characters, and neither
    /// holds a control or format (Cf, which covers the bidirectional controls) character.
    /// </summary>
    public static string? OperatorRefusal(string? rawName, string? rawContact)
    {
        if (rawName is null || rawContact is null) return MissingText;
        var name = rawName.Trim();
        var contact = rawContact.Trim();
        if (name.Length == 0 && contact.Length == 0) return null;
        if (name.Length == 0 || contact.Length == 0) return BothOrNeitherText;
        if (name.Length > MaxNameLength) return NameTooLongText;
        if (name.Any(IsControlOrFormat)) return NameCharactersText;
        if (contact.Length > MaxContactLength) return ContactTooLongText;
        return LooksLikeEmail(contact) ? null : ContactShapeText;
    }

    private static bool IsControlOrFormat(char c) => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format;

    /// <summary>One <c>@</c> with something either side, a dot inside the domain, and no whitespace, control or format characters.</summary>
    private static bool LooksLikeEmail(string contact)
    {
        if (contact.Any(c => char.IsWhiteSpace(c) || IsControlOrFormat(c))) return false;
        var at = contact.IndexOf('@');
        if (at <= 0 || at != contact.LastIndexOf('@') || at == contact.Length - 1) return false;
        var domain = contact[(at + 1)..];
        return domain.Length >= 3 && domain[1..^1].Contains('.');
    }

    /// <summary>The six bank feed rows, tracked, in one query.</summary>
    private static Task<List<Setting>> ReadRowsAsync(AppDbContext db, CancellationToken ct) =>
        db.Set<Setting>()
            .Where(s => s.Key == BankFeedSettingKeys.OperatorName || s.Key == BankFeedSettingKeys.OperatorContact
                || s.Key == BankFeedSettingKeys.ClientKey || s.Key == BankFeedSettingKeys.DpopKey
                || s.Key == BankFeedSettingKeys.ClientId || s.Key == BankFeedSettingKeys.AppId)
            .ToListAsync(ct);

    private static string? Value(List<Setting> rows, string key) => rows.SingleOrDefault(r => r.Key == key)?.Value;

    /// <summary>Sets one row of the read to <paramref name="value"/> (null removes it). Returns whether anything changes.</summary>
    private static bool Set(AppDbContext db, List<Setting> rows, string key, string? value)
    {
        var row = rows.SingleOrDefault(r => r.Key == key);
        if (value is null)
        {
            if (row is null) return false;
            db.Remove(row);
            rows.Remove(row);
            return true;
        }
        if (row is null)
        {
            var added = new Setting { Key = key, Value = value };
            db.Add(added);
            rows.Add(added);
            return true;
        }
        if (string.Equals(row.Value, value, StringComparison.Ordinal)) return false;
        row.Value = value;
        return true;
    }

    /// <summary>The one save. A row changed or removed since the read, or a first write that lost a race to the unique key, is 409.</summary>
    private static async Task<IResult?> SaveAsync(AppDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return Problem(StatusCodes.Status409Conflict, "Not allowed", ChangedText, ChangedCode);
        }
        catch (DbUpdateException ex) when (IsSettingKeyClash(ex))
        {
            return Problem(StatusCodes.Status409Conflict, "Not allowed", ChangedText, ChangedCode);
        }
    }

    /// <summary>
    /// True when the unique index on <see cref="Setting.Key"/> refused the save. Postgres names the index (SQLSTATE 23505);
    /// sqlite names the columns in its message. The whole chain of inner exceptions is searched.
    /// </summary>
    private static bool IsSettingKeyClash(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException { SqlState: "23505", ConstraintName: "IX_Settings_Key" }) return true;
            if (e is SqliteException { SqliteExtendedErrorCode: 2067 } sqlite && sqlite.Message.Contains("Settings.Key", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static BankFeedView View(HttpContext http, List<Setting> rows, BankFeedKeys keys, KeyStorageStatus storage)
    {
        var name = Value(rows, BankFeedSettingKeys.OperatorName) ?? "";
        var contact = Value(rows, BankFeedSettingKeys.OperatorContact) ?? "";
        var state = keys.Load(Value(rows, BankFeedSettingKeys.ClientKey), Value(rows, BankFeedSettingKeys.DpopKey)).State;
        var clientId = Value(rows, BankFeedSettingKeys.ClientId) ?? "";
        var appId = Value(rows, BankFeedSettingKeys.AppId) ?? "";
        var origin = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
        return new BankFeedView(
            name, contact,
            PrivacyLive: name.Length > 0 && contact.Length > 0,
            Keys: state switch
            {
                BankFeedKeyState.None => "none",
                BankFeedKeyState.Ready => "ready",
                _ => "unreadable",
            },
            storage.KeysInDataDir,
            origin + BankFeedPublicEndpoints.PrivacyPath,
            origin + BankFeedPublicEndpoints.JwksPath,
            PublicAddress.WarningFor(http.Request),
            KeysExistText, KeysNotKeptText, KeysUnreadableText,
            clientId, appId,
            ConnectReady: state == BankFeedKeyState.Ready && BankFeedIds.IsClientId(clientId) && BankFeedIds.IsAppId(appId));
    }

    private static IResult Problem(int status, string title, string detail, string code) =>
        Results.Problem(title: title, detail: detail, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });
}
