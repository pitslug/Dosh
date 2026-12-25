using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Someone's authenticator app and saved backup codes, on the test's own clock. All values are synthetic.</summary>
internal sealed class Phone(ManualClock clock, byte[] secret, IReadOnlyList<string> backupCodes)
{
    public byte[] Secret => secret;
    public IReadOnlyList<string> BackupCodes => backupCodes;

    /// <summary>The code shown now.</summary>
    public string Now => Totp.CodeAt(secret, Totp.StepAt(clock.Now));

    /// <summary>Waits for the next code, so it is one never used, and reads it.</summary>
    public string Next()
    {
        clock.Now += TimeSpan.FromSeconds(Totp.StepSeconds);
        return Now;
    }

    /// <summary>Six digits that are right for no step near now.</summary>
    public string Wrong()
    {
        var near = Enumerable.Range(-3, 7).Select(i => Totp.CodeAt(secret, Totp.StepAt(clock.Now) + i)).ToHashSet();
        return Enumerable.Range(100_000, 20).Select(n => n.ToString()).First(n => !near.Contains(n));
    }
}

/// <summary>Arrangements for two-step sign-in tests (docs/SPEC.md 4.45).</summary>
internal static class SecondFactorKit
{
    public const string Base = "/api/auth/me/second-factor";
    public const string Header = "X-Sign-In-Code";
    public const string MemberName = "member.one";
    public const string MemberPassword = "member-likes-limes-1";

    /// <summary>An app on a clock of its own, set up, with its administrator signed in on the client.</summary>
    public static async Task<(AuthApp App, HttpClient Admin, ManualClock Clock)> StartAsync(bool keysInDataDir = true, params (string, string)[] settings)
    {
        var clock = InviteKit.WholeSecondClock();
        var app = AuthApp.Start(keysInDataDir, clock, settings);
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        return (app, admin, clock);
    }

    /// <summary>As <see cref="StartAsync"/>, with the administrator's two-step sign-in on.</summary>
    public static async Task<(AuthApp App, HttpClient Admin, Phone Phone, ManualClock Clock)> StartWithItOnAsync(params (string, string)[] settings)
    {
        var (app, admin, clock) = await StartAsync(settings: settings);
        return (app, admin, await TurnOnAsync(admin, clock), clock);
    }

    /// <summary>Turns it on for whoever is signed in on <paramref name="client"/>, as the website does.</summary>
    public static async Task<Phone> TurnOnAsync(HttpClient client, ManualClock clock, string password = AuthTestKit.AdminPassword)
    {
        var started = await SendAsync(client, HttpMethod.Post, Base + "/start", new { currentPassword = password });
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var secret = FromBase32((string)(await JsonAsync(started))["secret"]!);
        var confirmed = await SendAsync(client, HttpMethod.Post, Base + "/confirm", new { code = Totp.CodeAt(secret, Totp.StepAt(clock.Now)) });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        return new Phone(clock, secret, await CodesAsync(confirmed));
    }

    public static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null, string? code = null, string? from = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (code is not null) request.Headers.TryAddWithoutValidation(Header, code);
        if (from is not null) request.Headers.Add("X-Forwarded-For", from); // the test server has no address, so this is believed
        return await client.SendAsync(request);
    }

    /// <summary>Signs in on a client that keeps nothing.</summary>
    public static Task<HttpResponseMessage> LoginAsync(AuthApp app, string? code = null, string username = AuthTestKit.AdminUsername,
        string password = AuthTestKit.AdminPassword, string? from = null) =>
        SendAsync(InviteKit.Bare(app), HttpMethod.Post, "/api/auth/login", code is null ? new { username, password } : new { username, password, code }, from: from);

    public static async Task<JsonNode> JsonAsync(HttpResponseMessage response) => JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

    public static async Task<List<string>> CodesAsync(HttpResponseMessage response) =>
        (await JsonAsync(response))["backupCodes"]!.AsArray().Select(c => (string)c!).ToList();

    /// <summary>A refusal: its status, its code, its <c>freshSignIn</c> word and its words, to the letter; and no cookie.</summary>
    public static async Task AssertRefusedAsync(HttpResponseMessage response, HttpStatusCode status, string? code, string? detail = null, string? freshSignIn = null)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(status == response.StatusCode, $"{(int)response.StatusCode}: {body}");
        var json = JsonNode.Parse(body)!;
        Assert.Equal(code, (string?)json["code"]);
        Assert.Equal(freshSignIn, (string?)json["freshSignIn"]);
        if (detail is not null) Assert.Equal(detail, (string?)json["detail"]);
        Assert.Null(SessionKit.CookieFrom(response));
    }

    public static async Task<(string State, int Left)> StateAsync(HttpClient client)
    {
        var json = await JsonAsync(await client.GetAsync(Base));
        return ((string)json["state"]!, (int)json["backupCodesLeft"]!);
    }

    public static Task<bool> IsOnAsync(AuthApp app, Guid userId) =>
        app.Db(db => db.Set<SecondFactor>().AnyAsync(f => f.UserId == userId && f.OnSince != null));

    public static Task<int> CodesLeftAsync(AuthApp app, Guid userId) => app.Db(db => db.Set<BackupCode>().CountAsync(c => c.UserId == userId));

    /// <summary>Puts a secret no key ring can read in place of the stored one, as after the keys were lost.</summary>
    public static Task LoseTheKeysAsync(AuthApp app) => app.Db(async db =>
    {
        foreach (var factor in await db.Set<SecondFactor>().ToListAsync()) factor.Secret = "bm90LWEtcHJvdGVjdGVkLXNlY3JldA";
        await db.SaveChangesAsync();
    });

    /// <summary>A save that spends an app's code.</summary>
    public static bool MovesAStep(DbContext db) => db.ChangeTracker.Entries<SecondFactor>().Any(e => e.State == EntityState.Modified);

    /// <summary>A save that uses (or removes) a backup code.</summary>
    public static bool RemovesABackupCode(DbContext db) => db.ChangeTracker.Entries<BackupCode>().Any(e => e.State == EntityState.Deleted);

    public static byte[] FromBase32(string text)
    {
        var bytes = new List<byte>();
        int bits = 0, held = 0;
        foreach (var c in text)
        {
            held = (held << 5) | "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c);
            bits += 5;
            if (bits < 8) continue;
            bits -= 8;
            bytes.Add((byte)(held >> bits));
            held &= (1 << bits) - 1;
        }
        return [.. bytes];
    }
}
