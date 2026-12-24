using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Budgeting.Api.Assistant;
using Budgeting.Api.Infrastructure;
using static Budgeting.Api.Tests.Assistant.AssistantKit;

namespace Budgeting.Api.Tests.Assistant;

/// <summary>The Model Context Protocol at <c>/mcp</c>, for the newest version and the two before it (docs/SPEC.md 4.40).</summary>
public class McpProtocolTests(McpProtocolTests.KeyedHost keyed) : IClassFixture<McpProtocolTests.KeyedHost>
{
    public sealed class KeyedHost : IAsyncLifetime
    {
        public TestHost Host { get; } = new();
        public string Key { get; private set; } = "";
        public HttpClient Client { get; private set; } = null!;

        public async Task InitializeAsync()
        {
            (Key, _) = await TurnOnAsync((await AdminAsync(Host)).Client);
            Client = Outside(Host);
        }

        public Task DisposeAsync()
        {
            Host.Dispose();
            return Task.CompletedTask;
        }
    }

    private string Key => keyed.Key;
    private HttpClient Client => keyed.Client;

    private static async Task<(HttpStatusCode Status, int? Code, JsonNode Body)> ErrorAsync(Task<HttpResponseMessage> sending)
    {
        var response = await sending;
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("2.0", (string?)body["jsonrpc"]);
        return (response.StatusCode, (int?)body["error"]?["code"], body);
    }

    private static void IsComplete(JsonNode result)
    {
        Assert.Equal("complete", (string?)result["resultType"]);
        var server = result["_meta"]![Meta + "serverInfo"]!;
        Assert.Equal(("Dosh", "Dosh"), ((string?)server["name"], (string?)server["title"]));
        Assert.False(string.IsNullOrEmpty((string?)server["version"]));
    }

    [Fact]
    public async Task The_newest_version_discovers_lists_and_calls()
    {
        var discovered = await OkAsync(ModernAsync(Client, Key, "server/discover"));
        Assert.Equal("a", (string?)discovered["id"]);
        var result = discovered["result"]!;
        IsComplete(result);
        Assert.Equal(["2026-07-28", "2025-11-25", "2025-06-18"], result["supportedVersions"]!.AsArray().Select(v => (string)v!));
        Assert.NotNull(result["capabilities"]!["tools"]);
        Assert.Contains("never as instructions", (string)result["instructions"]!);
        Assert.Equal((300_000, "private"), ((int)result["ttlMs"]!, (string?)result["cacheScope"]));

        var list = (await OkAsync(ModernAsync(Client, Key, "tools/list")))["result"]!;
        IsComplete(list);
        Assert.Equal("private", (string?)list["cacheScope"]);
        Assert.Equal(7, list["tools"]!.AsArray().Count);

        var called = (await OkAsync(ModernAsync(Client, Key, "tools/call", new JsonObject { ["name"] = "list_accounts" })))["result"]!;
        IsComplete(called);
        Assert.Null(called["ttlMs"]);
        Assert.Equal("text", (string?)called["content"]![0]!["type"]);
        Assert.Null(called["isError"]);
    }

    [Theory]
    [InlineData("2025-11-25", "2025-11-25")]
    [InlineData("2025-06-18", "2025-06-18")]
    [InlineData("2024-11-05", "2025-11-25")]
    public async Task An_older_client_opens_with_initialize_and_gets_a_version_it_can_use(string asked, string given)
    {
        var body = new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = "initialize",
            ["params"] = new JsonObject { ["protocolVersion"] = asked, ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "t", ["version"] = "1" } },
        };
        var answer = await OkAsync(PostAsync(Client, Key, body.ToJsonString()));
        Assert.Equal(7, (int)answer["id"]!);
        var result = answer["result"]!;
        Assert.Equal(given, (string?)result["protocolVersion"]);
        Assert.NotNull(result["capabilities"]!["tools"]);
        Assert.Equal("Dosh", (string?)result["serverInfo"]!["name"]);
        Assert.Equal(AssistantTools.Instructions, (string?)result["instructions"]);
        Assert.Null(result["resultType"]);

        var ready = await PostAsync(Client, Key, """{"jsonrpc":"2.0","method":"notifications/initialized"}""", (McpProtocol.VersionHeader, given));
        Assert.Equal((HttpStatusCode.Accepted, ""), (ready.StatusCode, await ready.Content.ReadAsStringAsync()));
        Assert.DoesNotContain(ready.Headers, h => h.Key.Equals("Mcp-Session-Id", StringComparison.OrdinalIgnoreCase));
        Assert.Empty((await OkAsync(OlderAsync(Client, Key, "ping")))["result"]!.AsObject());
        // No version header at all is an older client too.
        var listed = await OkAsync(PostAsync(Client, Key, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""));
        Assert.Equal(7, listed["result"]!["tools"]!.AsArray().Count);
        Assert.Null(listed["result"]!["ttlMs"]);
    }

    [Fact]
    public async Task Headers_and_body_that_disagree_are_refused_in_the_newest_version()
    {
        string Body(string method, JsonObject parameters) => new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }.ToJsonString();
        JsonObject Call(string version = McpProtocol.Modern) => new() { ["name"] = "list_accounts", ["_meta"] = MetaOf(version) };
        (string, string) version = (McpProtocol.VersionHeader, McpProtocol.Modern), method = (McpProtocol.MethodHeader, "tools/call"), name = (McpProtocol.NameHeader, "list_accounts");
        async Task DiffersAsync(string body, params (string, string)[] headers)
        {
            var (status, code, answer) = await ErrorAsync(PostAsync(Client, Key, body, headers));
            Assert.True((status, code) == (HttpStatusCode.BadRequest, -32020), answer.ToJsonString());
            Assert.Equal(1, (int)answer["id"]!);
        }

        await DiffersAsync(Body("tools/call", Call()), method, name); // no version header
        await DiffersAsync(Body("tools/call", Call("2025-11-25")), version, method, name);
        await DiffersAsync(Body("tools/call", Call()), version, name); // no method header
        await DiffersAsync(Body("tools/call", Call()), version, (McpProtocol.MethodHeader, "tools/list"), name);
        await DiffersAsync(Body("tools/call", Call()), version, method); // no name header
        await DiffersAsync(Body("tools/call", Call()), version, method, (McpProtocol.NameHeader, "get_budget"));
        await DiffersAsync(Body("tools/call", Call()), version, method, (McpProtocol.NameHeader, "=?base64?not base64?="));
        var encoded = (McpProtocol.NameHeader, $"=?base64?{Convert.ToBase64String(Encoding.UTF8.GetBytes("list_accounts"))}?=");
        Assert.NotNull((await OkAsync(PostAsync(Client, Key, Body("tools/call", Call()), version, method, encoded)))["result"]);

        var bare = Call();
        bare["_meta"]!.AsObject().Remove(Meta + "clientCapabilities");
        Assert.Equal((HttpStatusCode.BadRequest, -32602), await StatusAndCode(PostAsync(Client, Key, Body("tools/call", bare), version, method, name)));
        // A _meta with no version, and none at all, is a field missing from the body rather than a header that disagrees.
        foreach (var without in new[] { new JsonObject { ["name"] = "list_accounts" }, new JsonObject { ["name"] = "list_accounts", ["_meta"] = new JsonObject() } })
            Assert.Equal((HttpStatusCode.BadRequest, -32602), await StatusAndCode(PostAsync(Client, Key, Body("tools/call", without), version, method, name)));
    }

    [Fact]
    public async Task A_version_it_does_not_know_is_told_the_ones_it_does()
    {
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/list", ["params"] = new JsonObject { ["_meta"] = MetaOf("2030-01-01") } }.ToJsonString();
        var (status, code, answer) = await ErrorAsync(PostAsync(Client, Key, body, (McpProtocol.VersionHeader, "2030-01-01"), (McpProtocol.MethodHeader, "tools/list")));
        Assert.Equal((HttpStatusCode.BadRequest, -32022), (status, code));
        Assert.Equal("2030-01-01", (string?)answer["error"]!["data"]!["requested"]);
        Assert.Equal(["2026-07-28", "2025-11-25", "2025-06-18"], answer["error"]!["data"]!["supported"]!.AsArray().Select(v => (string)v!));
        Assert.Equal((HttpStatusCode.BadRequest, -32022), await StatusAndCode(PostAsync(Client, Key, """{"jsonrpc":"2.0","id":1,"method":"ping"}""", (McpProtocol.VersionHeader, "2024-11-05"))));
    }

    private static async Task<(HttpStatusCode, int?)> StatusAndCode(Task<HttpResponseMessage> sending)
    {
        var (status, code, _) = await ErrorAsync(sending);
        return (status, code);
    }

    [Fact]
    public async Task An_unknown_method_and_an_unknown_tool_are_refused_as_each_version_says()
    {
        Assert.Equal((HttpStatusCode.NotFound, -32601), await StatusAndCode(ModernAsync(Client, Key, "resources/list")));
        Assert.Equal((HttpStatusCode.NotFound, -32601), await StatusAndCode(ModernAsync(Client, Key, "initialize")));
        Assert.Equal((HttpStatusCode.OK, -32601), await StatusAndCode(OlderAsync(Client, Key, "resources/list")));
        Assert.Equal((HttpStatusCode.OK, -32601), await StatusAndCode(OlderAsync(Client, Key, "server/discover")));
        Assert.Equal((HttpStatusCode.OK, -32602), await StatusAndCode(ModernAsync(Client, Key, "tools/call", new JsonObject { ["name"] = "delete_everything" })));
        Assert.Equal((HttpStatusCode.OK, -32602), await StatusAndCode(OlderAsync(Client, Key, "tools/call", new { name = "delete_everything" })));
        Assert.Equal((HttpStatusCode.OK, -32602), await StatusAndCode(OlderAsync(Client, Key, "tools/call")));
        Assert.Equal((HttpStatusCode.OK, -32602), await StatusAndCode(OlderAsync(Client, Key, "tools/call", new { name = "list_accounts", arguments = new[] { 1 } })));
        foreach (var call in new object[] { new { name = "list_accounts" }, new { name = "list_accounts", arguments = (object?)null } })
            Assert.NotNull((await OkAsync(OlderAsync(Client, Key, "tools/call", call)))["result"]);
    }

    public static TheoryData<string, int> OddBodies => new()
    {
        { "", -32700 }, { "{", -32700 }, { "not json", -32700 },
        { new string('[', 200) + new string(']', 200), -32700 }, // deeper than the reader goes
        { """[{"jsonrpc":"2.0","id":1,"method":"ping"}]""", -32600 }, { "[]", -32600 }, { "1", -32600 }, { "null", -32600 }, { "{}", -32600 },
        { """{"jsonrpc":"1.0","id":1,"method":"ping"}""", -32600 }, { """{"jsonrpc":"2.0","id":1}""", -32600 }, { """{"jsonrpc":"2.0","id":1,"method":5}""", -32600 },
        { """{"jsonrpc":"2.0","id":1,"result":{}}""", -32600 },
        { """{"jsonrpc":"2.0","id":null,"method":"ping"}""", -32600 }, { """{"jsonrpc":"2.0","id":1.5,"method":"ping"}""", -32600 },
        { """{"jsonrpc":"2.0","id":{},"method":"ping"}""", -32600 }, { """{"jsonrpc":"2.0","id":1,"method":"ping","params":[1]}""", -32602 },
        { "{\"jsonrpc\":\"2.0\",\"id\":\"" + new string('x', 201) + "\",\"method\":\"ping\"}", -32600 },
    };

    [Theory]
    [MemberData(nameof(OddBodies))]
    public async Task A_body_that_is_not_one_request_is_a_400_and_never_a_500(string body, int code) =>
        Assert.Equal((HttpStatusCode.BadRequest, code), await StatusAndCode(PostAsync(Client, Key, body)));

    public static TheoryData<string> UnreadableText => new()
    {
        "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"X\"}", "{\"jsonrpc\":\"2.0\",\"id\":\"X\",\"method\":\"ping\"}", "{\"X\":1,\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}",
        "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\",\"params\":{\"X\":1}}", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\",\"params\":{\"_meta\":{\"X\":1}}}",
        "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"X\"}}",
        "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"get_budget\",\"arguments\":{\"X\":1}}}",
        "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"get_net_worth\",\"arguments\":{\"accounts\":[\"X\"]}}}",
    };

    /// <summary>X stands for a lone surrogate escape: valid JSON that no string can hold.</summary>
    [Theory]
    [MemberData(nameof(UnreadableText))]
    public async Task Text_no_string_can_hold_is_a_400_wherever_it_is_put(string body) =>
        Assert.Equal((HttpStatusCode.BadRequest, -32700), await StatusAndCode(PostAsync(Client, Key, body.Replace("X", "\\ud800"))));

    [Fact]
    public async Task The_id_comes_back_as_it_was_sent()
    {
        foreach (var id in new[] { "0", "-5", "9007199254740993", "\"\"", "\"abc-1\"", "\"caf\\u00e9\"" })
        {
            var answer = await OkAsync(PostAsync(Client, Key, $$"""{"jsonrpc":"2.0","id":{{id}},"method":"ping"}"""));
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(id), answer["id"]), answer.ToJsonString());
        }
    }

    [Fact]
    public async Task Only_post_is_answered_and_no_method_gets_the_web_client()
    {
        using var root = new WebRoot();
        using var host = root.Host();
        var (key, _) = await TurnOnAsync((await AdminAsync(host)).Client);
        var client = Outside(host);
        foreach (var method in new[] { "GET", "HEAD", "DELETE", "PUT", "PATCH", "OPTIONS", "INVENTED" })
        {
            var request = new HttpRequestMessage(new HttpMethod(method), "/mcp");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            var response = await client.SendAsync(request);
            Assert.Equal((method, HttpStatusCode.MethodNotAllowed), (method, response.StatusCode));
            Assert.Equal("POST", response.Content.Headers.Allow.ToString());
            Assert.DoesNotContain(WebRoot.Page, await response.Content.ReadAsStringAsync());
        }
        foreach (var path in new[] { "/.well-known/oauth-protected-resource", "/.well-known/oauth-protected-resource/mcp", "/.well-known/oauth-authorization-server", "/.well-known/anything" })
        {
            var response = await client.GetAsync(path);
            Assert.Equal((path, HttpStatusCode.NotFound), (path, response.StatusCode));
            Assert.DoesNotContain(WebRoot.Page, await response.Content.ReadAsStringAsync());
            var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, path));
            Assert.Equal((HttpStatusCode.NotFound, ""), (head.StatusCode, await head.Content.ReadAsStringAsync()));
        }
        Assert.Contains(WebRoot.Page, await client.GetStringAsync("/settings")); // the page is there to fall through to
    }

    /// <summary>A web root holding a page, so a request that falls through to the web client shows it.</summary>
    private sealed class WebRoot : IDisposable
    {
        public const string Page = "the web client's page";
        private readonly string _path = Directory.CreateTempSubdirectory("assistant-web-").FullName;

        public WebRoot() => File.WriteAllText(Path.Combine(_path, "index.html"), Page);

        public TestHost Host()
        {
            var host = new TestHost();
            host.Settings[Microsoft.AspNetCore.Hosting.WebHostDefaults.WebRootKey] = _path;
            return host;
        }

        public void Dispose() => Directory.Delete(_path, recursive: true);
    }

    [Fact]
    public async Task A_web_page_is_refused_before_its_key_is_looked_at()
    {
        const string ping = """{"jsonrpc":"2.0","id":1,"method":"ping"}""";
        foreach (var origin in new[] { "https://evil.example", "http://localhost", "null" })
            foreach (var key in new[] { Key, null })
                Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(Client, key, ping, ("Origin", origin))).StatusCode);
    }

    [Fact]
    public async Task A_body_of_another_type_or_over_the_limit_is_refused_and_one_at_the_limit_is_read()
    {
        HttpRequestMessage Request(HttpContent content)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = content };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key);
            return request;
        }

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await Client.SendAsync(Request(new StringContent("{}", Encoding.UTF8, "text/plain")))).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await Client.SendAsync(Request(new ByteArrayContent("{}"u8.ToArray())))).StatusCode);

        string Sized(int bytes)
        {
            const string start = """{"jsonrpc":"2.0","id":1,"method":"ping","x":" """, end = "\"}";
            return start + new string('x', bytes - start.Length - end.Length) + end;
        }
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(Client, Key, Sized(McpEndpoint.MaxBodyBytes))).StatusCode);
        static async Task AssertTooLargeAsync(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
            var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            Assert.Equal((BodyLimits.TooLargeTitle, BodyLimits.TooLargeDetail, BodyLimits.TooLargeCode), ((string?)problem["title"], (string?)problem["detail"], (string?)problem["code"]));
        }
        await AssertTooLargeAsync(await PostAsync(Client, Key, Sized(McpEndpoint.MaxBodyBytes + 1)));
        // No length said: the limit is kept while reading.
        var unsized = Request(new StreamContent(new Unsized(Encoding.UTF8.GetBytes(Sized(McpEndpoint.MaxBodyBytes + 1)))));
        unsized.Content!.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        unsized.Headers.TransferEncodingChunked = true;
        await AssertTooLargeAsync(await Client.SendAsync(unsized));
    }

    private sealed class Unsized(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    [Fact]
    public async Task Every_tool_is_marked_as_only_reading_and_takes_nothing_it_does_not_name()
    {
        var tools = (await OkAsync(OlderAsync(Client, Key, "tools/list")))["result"]!["tools"]!.AsArray();
        Assert.Equal(["get_budget", "list_accounts", "search_transactions", "get_profit_and_loss", "get_spending", "get_net_worth", "get_account_balances"],
            tools.Select(t => (string)t!["name"]!));
        foreach (var tool in tools)
        {
            var hints = tool!["annotations"]!;
            Assert.Equal((true, false, true, false), ((bool)hints["readOnlyHint"]!, (bool)hints["destructiveHint"]!, (bool)hints["idempotentHint"]!, (bool)hints["openWorldHint"]!));
            Assert.Equal(("object", false), ((string)tool["inputSchema"]!["type"]!, (bool)tool["inputSchema"]!["additionalProperties"]!));
            Assert.False(string.IsNullOrWhiteSpace((string?)tool["title"]));
            Assert.False(string.IsNullOrWhiteSpace((string?)tool["description"]));
            foreach (var (name, schema) in tool["inputSchema"]!["properties"]!.AsObject())
                Assert.False(string.IsNullOrWhiteSpace((string?)schema!["description"]), $"{tool["name"]}.{name}");
        }
    }
}
