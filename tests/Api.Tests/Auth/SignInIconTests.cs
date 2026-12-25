using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>The single sign-on button's icon (docs/SPEC.md 4.1c): upload, removal and the anonymous image.</summary>
public class SignInIconTests
{
    private const string IconPath = "/api/auth/settings/icon";

    private static Task<HttpResponseMessage> Upload(HttpClient client, byte[] bytes, string contentType = "application/octet-stream")
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return client.PutAsync(IconPath, content);
    }

    private static async Task<string?> ConfigIconUrl(HttpClient client) =>
        (await client.GetFromJsonAsync<AuthEndpoints.ConfigResponse>("/api/auth/config"))!.OidcIconUrl;

    private static async Task<(AuthApp App, HttpClient Admin)> StartAsync()
    {
        var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        return (app, admin);
    }

    public static TheoryData<string, string> Kinds() => new()
    {
        { "png", "image/png" },
        { "jpeg", "image/jpeg" },
        { "webp", "image/webp" },
        { "svg", "image/svg+xml" },
    };

    private static byte[] Sample(string kind) => kind switch
    {
        "png" => ImageKindsTests.Png,
        "jpeg" => ImageKindsTests.Jpeg,
        "webp" => ImageKindsTests.WebP,
        _ => Encoding.UTF8.GetBytes(ImageKindsTests.Svg),
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Each_kind_is_accepted_and_served_back_byte_for_byte_with_its_own_content_type(string kind, string contentType)
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        var bytes = Sample(kind);

        var upload = await Upload(admin, bytes);
        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);

        var url = await ConfigIconUrl(app.Client());
        Assert.NotNull(url);
        var image = await app.Client().GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal(contentType, image.Content.Headers.ContentType!.MediaType);
        Assert.Equal(bytes, await image.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task A_file_with_a_wrong_extension_or_header_is_typed_by_its_bytes()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;

        var upload = await Upload(admin, ImageKindsTests.Png, "image/svg+xml");
        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);

        var image = await app.Client().GetAsync(await ConfigIconUrl(admin));
        Assert.Equal("image/png", image.Content.Headers.ContentType!.MediaType);
    }

    [Theory]
    [InlineData("just some notes, not a picture", "text/plain")]
    [InlineData("<!DOCTYPE html><html><body><script>alert(1)</script></body></html>", "image/svg+xml")]
    [InlineData("<?xml version=\"1.0\"?><html xmlns=\"http://www.w3.org/1999/xhtml\"><svg/></html>", "image/svg+xml")]
    public async Task A_text_file_an_html_file_and_an_svg_whose_root_is_not_svg_are_refused(string text, string header)
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;

        var response = await Upload(admin, Encoding.UTF8.GetBytes(text), header);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal(SignInIconEndpoints.WrongKindDetail, (string?)problem["detail"]);
        Assert.Null(await ConfigIconUrl(admin));
    }

    [Fact]
    public async Task One_byte_over_the_limit_is_413_and_exactly_the_limit_is_accepted()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        byte[] Padded(int length)
        {
            var bytes = new byte[length];
            ImageKindsTests.Png.CopyTo(bytes, 0);
            return bytes;
        }

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Upload(admin, Padded(SignInIconEndpoints.MaxBytes + 1))).StatusCode);
        Assert.Null(await ConfigIconUrl(admin));
        Assert.Equal(HttpStatusCode.OK, (await Upload(admin, Padded(SignInIconEndpoints.MaxBytes))).StatusCode);
    }

    [Fact]
    public async Task An_oversized_body_sent_without_a_length_is_413()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        var bytes = new byte[SignInIconEndpoints.MaxBytes * 3];
        ImageKindsTests.Png.CopyTo(bytes, 0);
        var content = new StreamContent(new UnknownLengthStream(bytes));

        var response = await admin.PutAsync(IconPath, content);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task A_body_with_no_length_that_never_ends_is_refused_without_reading_it_to_the_end()
    {
        // The memory bound: a server that read the whole body before judging it would never answer this one, so the
        // answer itself shows the read stopped. The test's own wait only keeps a failure from hanging the run.
        var (app, admin) = await StartAsync();
        await using var _ = app;
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var response = await admin.PutAsync(IconPath, new StreamContent(new EndlessStream(ImageKindsTests.Png)), wait.Token);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        // The endpoint's own words, not a framework limit's: the endpoint itself stopped reading.
        Assert.Contains(SignInIconEndpoints.TooLargeDetail, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_icon_response_carries_nosniff_a_sandboxing_content_policy_and_an_inline_disposition()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        await Upload(admin, Encoding.UTF8.GetBytes(ImageKindsTests.Svg));

        var image = await app.Client().GetAsync(await ConfigIconUrl(admin));

        Assert.Equal("nosniff", string.Join(",", image.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("default-src 'none'; style-src 'unsafe-inline'; sandbox", string.Join(",", image.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("inline; filename=\"icon\"", string.Join(",", image.Content.Headers.GetValues("Content-Disposition")));
        Assert.Equal("image/svg+xml", image.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task A_failure_while_serving_the_icon_still_answers_with_nosniff_and_the_sandboxing_content_policy()
    {
        var failing = new FailingImageRead();
        var app = AuthApp.Start();
        await using var _ = app;
        app.Host.Interceptors.Add(failing);
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        await Upload(admin, ImageKindsTests.Png);
        failing.Armed = true;

        var image = await app.Client().GetAsync("/api/auth/oidc/icon");

        Assert.Equal(HttpStatusCode.InternalServerError, image.StatusCode);
        Assert.Equal("nosniff", string.Join(",", image.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("default-src 'none'; style-src 'unsafe-inline'; sandbox", string.Join(",", image.Headers.GetValues("Content-Security-Policy")));
    }

    /// <summary>Throws on a read of the stored images while armed, as a database that fails mid-request would.</summary>
    private sealed class FailingImageRead : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Armed && command.CommandText.Contains("StoredImages", StringComparison.Ordinal)) throw new InvalidOperationException("Synthetic failure.");
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task The_hashed_address_is_cached_for_a_year_and_any_other_version_gets_the_current_image_uncached()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        await Upload(admin, ImageKindsTests.Jpeg);
        var url = await ConfigIconUrl(admin);

        var current = await app.Client().GetAsync(url);
        Assert.True(current.Headers.CacheControl!.Public);
        Assert.Equal(TimeSpan.FromSeconds(31536000), current.Headers.CacheControl.MaxAge);
        Assert.Contains("immutable", current.Headers.GetValues("Cache-Control").Single());

        foreach (var other in new[] { "/api/auth/oidc/icon?v=000000000000", "/api/auth/oidc/icon" })
        {
            var stale = await app.Client().GetAsync(other);
            Assert.Equal(HttpStatusCode.OK, stale.StatusCode);
            Assert.True(stale.Headers.CacheControl!.NoCache);
            Assert.Equal(ImageKindsTests.Jpeg, await stale.Content.ReadAsByteArrayAsync());
        }
    }

    [Fact]
    public async Task A_member_cannot_upload_or_remove_the_icon()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        await CreateUserAsync(admin, "icon.member", "member-likes-limes-1");
        var member = app.Client();
        await Login(member, "icon.member", "member-likes-limes-1");
        await Upload(admin, ImageKindsTests.Png);

        Assert.Equal(HttpStatusCode.Forbidden, (await Upload(member, ImageKindsTests.Jpeg)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync(IconPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Upload(app.Client(), ImageKindsTests.Jpeg)).StatusCode);

        var image = await app.Client().GetAsync(await ConfigIconUrl(admin));
        Assert.Equal(ImageKindsTests.Png, await image.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Uploading_and_removing_need_no_fresh_sign_in()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;

        // No currentPassword anywhere, and no recent re-authentication: both still succeed.
        Assert.Equal(HttpStatusCode.OK, (await Upload(admin, ImageKindsTests.Png)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync(IconPath)).StatusCode);
    }

    [Fact]
    public async Task The_anonymous_image_needs_no_session_and_is_404_when_there_is_no_icon()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;

        Assert.Equal(HttpStatusCode.NotFound, (await app.Client().GetAsync("/api/auth/oidc/icon")).StatusCode);

        await Upload(admin, ImageKindsTests.Png);
        Assert.Equal(HttpStatusCode.OK, (await app.Client().GetAsync("/api/auth/oidc/icon")).StatusCode);
    }

    [Fact]
    public async Task The_icon_address_changes_when_the_image_changes_and_is_null_after_removal()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        Assert.Null(await ConfigIconUrl(admin));

        await Upload(admin, ImageKindsTests.Png);
        var first = await ConfigIconUrl(admin);
        await Upload(admin, ImageKindsTests.Jpeg);
        var second = await ConfigIconUrl(admin);

        Assert.StartsWith("/api/auth/oidc/icon?v=", first);
        Assert.Equal("/api/auth/oidc/icon?v=".Length + 12, first!.Length);
        Assert.NotEqual(first, second);

        var removed = await admin.DeleteAsync(IconPath);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Null(await ConfigIconUrl(admin));
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync(IconPath)).StatusCode); // 200 with no icon too
    }

    [Fact]
    public async Task The_sign_in_settings_carry_the_same_icon_address_and_the_upload_returns_them()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;

        var upload = await Upload(admin, ImageKindsTests.WebP);
        var fromUpload = JsonNode.Parse(await upload.Content.ReadAsStringAsync())!;
        var settings = JsonNode.Parse(await admin.GetStringAsync("/api/auth/settings"))!;
        var url = await ConfigIconUrl(admin);

        Assert.Equal(url, (string?)fromUpload["iconUrl"]);
        Assert.Equal(url, (string?)settings["iconUrl"]);
        Assert.NotNull(fromUpload["oidc"]); // the GET /auth/settings shape

        var removed = JsonNode.Parse(await (await admin.DeleteAsync(IconPath)).Content.ReadAsStringAsync())!;
        Assert.Null((string?)removed["iconUrl"]);
    }

    [Fact]
    public async Task The_invite_lookup_carries_the_same_icon_address()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        await Upload(admin, ImageKindsTests.Png);
        var created = await PostJson(admin, "/api/users/invites", new { displayName = "Icon Guest", isAdmin = false, currentPassword = AdminPassword });
        var token = (await created.Content.ReadFromJsonAsync<InviteEndpoints.CreatedInviteResponse>())!.Token;

        var lookup = await PostJson(app.Client(), "/api/auth/invites/lookup", new { token });

        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        Assert.Equal(await ConfigIconUrl(admin), (await lookup.Content.ReadFromJsonAsync<InviteEndpoints.LookupResponse>())!.OidcIconUrl);
    }

    [Fact]
    public async Task Replacing_the_icon_leaves_one_row()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;

        await Upload(admin, ImageKindsTests.Png);
        await Upload(admin, ImageKindsTests.Jpeg);
        await Upload(admin, Encoding.UTF8.GetBytes(ImageKindsTests.Svg));

        var rows = await app.Db(db => db.Set<StoredImage>().ToListAsync());
        var row = Assert.Single(rows);
        Assert.Equal(StoredImage.OidcIconKey, row.Key);
        Assert.Equal("image/svg+xml", row.ContentType);
    }

    [Fact]
    public async Task Nothing_about_the_image_is_logged_beyond_its_kind_and_size()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        const string marker = "distinctive-marker-text";

        await Upload(admin, Encoding.UTF8.GetBytes($"<svg xmlns=\"http://www.w3.org/2000/svg\"><title>{marker}</title></svg>"));

        Assert.Contains("image/svg+xml", app.Logs.All, StringComparison.Ordinal);
        Assert.DoesNotContain(marker, app.Logs.All, StringComparison.Ordinal);
    }

    /// <summary>A body whose length the client cannot know, so it is sent chunked with no Content-Length.</summary>
    private sealed class UnknownLengthStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    /// <summary>A body with no length that never ends: the given start, then zero bytes for ever.</summary>
    private sealed class EndlessStream(byte[] start) : Stream
    {
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            for (var i = 0; i < count; i++, _position++)
                buffer[offset + i] = _position < start.Length ? start[_position] : (byte)0;
            return count;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
