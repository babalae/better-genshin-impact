using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using BetterGenshinImpact.Service.ExternalAccess;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Events;
using BetterGenshinImpact.Service.ExternalAccess.Http;
using BetterGenshinImpact.Service.ExternalAccess.Instances;
using BetterGenshinImpact.Service.ExternalAccess.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.ServiceTests.ExternalAccess;

/// <summary>用真实的本机端口检查鉴权、参数合并、错误格式、事件流和 MCP。操作本身使用替身。</summary>
public sealed class ExternalWebServerTests : IDisposable
{
    /// <summary>令牌文件所在的临时目录。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-external-" + Guid.NewGuid().ToString("N"));

    /// <summary>访问令牌。</summary>
    private readonly ExternalAccessTokenService _tokens;

    /// <summary>事件中心。</summary>
    private readonly ExternalEventHub _events = new("primary");

    public ExternalWebServerTests()
    {
        _tokens = new ExternalAccessTokenService(Path.Combine(_directory, "token.json"));
        _tokens.EnsureToken();
    }

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(_directory, true);

    /// <summary>没有令牌、令牌错误时拒绝；重新生成后旧令牌立即失效。</summary>
    [Fact]
    public async Task Token_ShouldBeRequiredAndReplaceable()
    {
        await using var server = await StartAsync();
        using var anonymous = new HttpClient { BaseAddress = server.Client.BaseAddress };
        var response = await anonymous.GetAsync("status");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ExternalErrorCodes.Unauthorized, await ReadErrorCodeAsync(response));
        // 只有日志 WebSocket 接受地址中的令牌
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"status?access_token={_tokens.Token}")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await server.Client.GetAsync("status")).StatusCode);
        _tokens.RegenerateToken();
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Client.GetAsync("status")).StatusCode);
    }

    /// <summary>拒绝非本机 Host，允许网页跨域调用。</summary>
    [Fact]
    public async Task HostAndCors_ShouldBeChecked()
    {
        await using var server = await StartAsync();
        using var rebinding = new HttpRequestMessage(HttpMethod.Get, "status");
        rebinding.Headers.Host = "example.com";
        Assert.Equal(HttpStatusCode.BadRequest, (await server.Client.SendAsync(rebinding)).StatusCode);

        // 预检请求不带令牌
        using var anonymous = new HttpClient { BaseAddress = server.Client.BaseAddress };
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "triggers/auto_pick");
        preflight.Headers.Add("Origin", "https://example.com");
        preflight.Headers.Add("Access-Control-Request-Method", "PATCH");
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization");
        var response = await anonymous.SendAsync(preflight);
        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal("*", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
    }

    /// <summary>路径、查询字符串和请求体合并成同一个参数对象，路径优先。</summary>
    [Fact]
    public async Task Arguments_ShouldBeMerged()
    {
        await using var server = await StartAsync();
        var trigger = await server.Client.PatchAsJsonAsync("triggers/auto_pick", new { id = "other", enabled = true });
        var data = await trigger.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("auto_pick", (string?)data!["id"]);
        Assert.True((bool)data["enabled"]!);

        var runs = await server.Client.GetFromJsonAsync<JsonObject>("runs?active=true&limit=5");
        Assert.True((bool)runs!["active"]!);
        Assert.Equal(5, (int)runs["limit"]!);
    }

    /// <summary>缺少参数、未知参数、类型错误和损坏的 JSON 都返回参数错误。</summary>
    [Fact]
    public async Task InvalidArguments_ShouldReturnBadRequest()
    {
        await using var server = await StartAsync();
        HttpResponseMessage[] responses =
        [
            await server.Client.PatchAsJsonAsync("triggers/auto_pick", new { }),
            await server.Client.GetAsync("runs?unknown=1"),
            await server.Client.GetAsync("runs?limit=abc"),
            await server.Client.GetAsync("runs?active=yes"),
            await server.Client.PatchAsync("triggers/auto_pick", new StringContent("{", null, "application/json"))
        ];
        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(ExternalErrorCodes.InvalidArgument, await ReadErrorCodeAsync(response));
        }
    }

    /// <summary>没有返回数据时为 204，开始后台工作时为 202，异常按类型转换为错误码。</summary>
    [Fact]
    public async Task Results_ShouldUseStatusCodes()
    {
        await using var server = await StartAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await server.Client.PostAsync("activity/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await server.Client.PostAsync("runtime/start", null)).StatusCode);

        var missing = await server.Client.GetAsync("plans/none");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(ExternalErrorCodes.NotFound, await ReadErrorCodeAsync(missing));
        var failed = await server.Client.PostAsync("activity/pause", null);
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        Assert.Equal(ExternalErrorCodes.OperationFailed, await ReadErrorCodeAsync(failed));
        Assert.Equal(ExternalErrorCodes.InternalError, await ReadErrorCodeAsync(await server.Client.GetAsync("version")));
        Assert.Equal(ExternalErrorCodes.NotFound, await ReadErrorCodeAsync(await server.Client.GetAsync("no-such-api")));
        Assert.Equal(HttpStatusCode.OK, (await server.Client.GetAsync("instances")).StatusCode);
    }

    /// <summary>子实例只接受带自己 ID 的地址，并拒绝只在主实例提供的操作。</summary>
    [Fact]
    public async Task ChildInstance_ShouldCheckAddressAndScope()
    {
        var identity = ExternalInstanceIdentity.ForWebView("小号A");
        await using var server = await StartAsync(identity);
        Assert.Equal(HttpStatusCode.OK, (await server.Client.GetAsync("status")).StatusCode);
        Assert.Equal(ExternalErrorCodes.NotAvailable, await ReadErrorCodeAsync(await server.Client.GetAsync("instances")));

        var root = new Uri(server.Client.BaseAddress!, "/");
        foreach (var path in new[] { "api/v1/status", "i/webview-00000000/api/v1/status" })
        {
            var response = await server.Client.GetAsync(new Uri(root, path));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(ExternalErrorCodes.InstanceMismatch, await ReadErrorCodeAsync(response));
        }
    }

    /// <summary>主实例拒绝带实例 ID 的地址，避免旧的子实例地址误操作主实例。</summary>
    [Fact]
    public async Task PrimaryInstance_ShouldRejectChildAddress()
    {
        await using var server = await StartAsync();
        var response = await server.Client.GetAsync(new Uri(server.Client.BaseAddress!, "/i/child_session/api/v1/status"));
        Assert.Equal(ExternalErrorCodes.InstanceMismatch, await ReadErrorCodeAsync(response));
    }

    /// <summary>端口被占用时使用下一个；没有可用端口时报错。</summary>
    [Fact]
    public async Task OccupiedPort_ShouldUseNext()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var occupied = ((IPEndPoint)listener.LocalEndpoint).Port;
        var free = GetFreePort();
        var server = CreateServer(ExternalInstanceIdentity.ChildSession);
        var (application, port) = await server.StartAsync([occupied, free], default);
        await using var _ = application;
        Assert.Equal(free, port);
        await Assert.ThrowsAsync<InvalidOperationException>(() => server.StartAsync([occupied], default));
    }

    /// <summary>事件以 SSE 推送。</summary>
    [Fact]
    public async Task Events_ShouldBeStreamed()
    {
        await using var server = await StartAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await server.Client.GetAsync("events", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        Assert.Equal(": connected", await reader.ReadLineAsync(timeout.Token));
        await reader.ReadLineAsync(timeout.Token);

        _events.Publish("runtime.changed", new { state = "running" });
        Assert.Equal("event: runtime.changed", await reader.ReadLineAsync(timeout.Token));
        var data = JsonNode.Parse((await reader.ReadLineAsync(timeout.Token))!["data: ".Length..])!;
        Assert.Equal("primary", (string?)data["instance"]);
        Assert.Equal("running", (string?)data["data"]!["state"]);
    }

    /// <summary>接口描述需要令牌。</summary>
    [Fact]
    public async Task OpenApi_ShouldBeServed()
    {
        await using var server = await StartAsync();
        var document = await server.Client.GetFromJsonAsync<JsonObject>("openapi.json");
        Assert.NotNull(document!["paths"]!["/triggers/{id}"]!["patch"]);
        using var anonymous = new HttpClient { BaseAddress = server.Client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("openapi.json")).StatusCode);
    }

    /// <summary>网页文件不需要令牌，网页内部的地址由 index.html 处理；接口仍然需要令牌，也不能读取目录之外的文件。</summary>
    [Fact]
    public async Task WebUi_ShouldBeServedWithoutToken()
    {
        var directory = Path.Combine(_directory, "webui");
        Directory.CreateDirectory(Path.Combine(directory, "assets"));
        await File.WriteAllTextAsync(Path.Combine(directory, "index.html"), "<p>首页</p>");
        await File.WriteAllTextAsync(Path.Combine(directory, "assets", "app.js"), "app");
        await using var server = await StartAsync(webUiDirectory: directory);
        using var browser = new HttpClient { BaseAddress = new Uri(server.Client.BaseAddress!, "/") };

        Assert.Equal("<p>首页</p>", await browser.GetStringAsync(""));
        Assert.Equal("<p>首页</p>", await browser.GetStringAsync("plans/pln_1"));
        var script = await browser.GetAsync("assets/app.js");
        Assert.Equal("text/javascript", script.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("assets/none.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("%2e%2e%2ftoken.json")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("api/v1/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("mcp")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync("", null)).StatusCode);
    }

    /// <summary>没有网页文件时给出说明。</summary>
    [Fact]
    public async Task WebUi_ShouldExplainMissingFiles()
    {
        await using var server = await StartAsync(webUiDirectory: Path.Combine(_directory, "none"));
        var response = await server.Client.GetAsync(new Uri(server.Client.BaseAddress!, "/"));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("没有找到网页版", await response.Content.ReadAsStringAsync());
    }

    /// <summary>MCP 工具与 HTTP 使用同一批操作和同样的错误内容。</summary>
    [Fact]
    public async Task Mcp_ShouldExposeOperations()
    {
        await using var server = await StartAsync();
        var tools = await CallMcpAsync(server.Client, "tools/list", new JsonObject());
        var tool = tools["tools"]!.AsArray().Single(item => (string?)item!["name"] == "triggers_update")!;
        Assert.Equal(["id", "enabled"], tool["inputSchema"]!["required"]!.AsArray().Select(item => (string)item!));

        var result = await CallMcpAsync(server.Client, "tools/call", new JsonObject
        {
            ["name"] = "triggers_update", ["arguments"] = new JsonObject { ["id"] = "auto_pick", ["enabled"] = true }
        });
        Assert.Contains("auto_pick", (string)result["content"]![0]!["text"]!);

        var error = await CallMcpAsync(server.Client, "tools/call", new JsonObject
        {
            ["name"] = "plans_get", ["arguments"] = new JsonObject { ["planId"] = "none" }
        });
        Assert.True((bool)error["isError"]!);
        Assert.Contains(ExternalErrorCodes.NotFound, (string)error["content"]![0]!["text"]!);
    }

    /// <summary>发送一次 MCP 请求并取得结果。</summary>
    private static async Task<JsonNode> CallMcpAsync(HttpClient client, string method, JsonObject parameters)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(client.BaseAddress!, "/mcp"))
        {
            Content = JsonContent.Create(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters })
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        var json = body.Split('\n').FirstOrDefault(line => line.StartsWith("data: "))?["data: ".Length..] ?? body;
        return JsonNode.Parse(json)!["result"] ?? throw new InvalidOperationException(body);
    }

    /// <summary>读取错误码。</summary>
    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
        => (string?)(await response.Content.ReadFromJsonAsync<JsonObject>())!["code"];

    /// <summary>建立使用替身操作的服务。</summary>
    private ExternalWebServer CreateServer(ExternalInstanceIdentity identity, string? webUiDirectory = null) => new(
        new ExternalAccessFeatures(true, true, true, webUiDirectory), identity, _tokens,
        new ExternalOperationRegistry([new FakeOperations()], identity.PathPrefix.Length == 0, NullLogger<ExternalOperationRegistry>.Instance),
        _events, new ExternalLogWebSocketHandler(new ExternalLogHub()));

    /// <summary>启动服务并建立带令牌的客户端。</summary>
    private async Task<TestServer> StartAsync(ExternalInstanceIdentity? identity = null, string? webUiDirectory = null)
    {
        identity ??= ExternalInstanceIdentity.Primary;
        var (application, port) = await CreateServer(identity, webUiDirectory).StartAsync([GetFreePort(), GetFreePort()], default);
        var client = new HttpClient { BaseAddress = new Uri(identity.GetBaseUrl(port) + "/") };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _tokens.Token);
        return new TestServer(application, client);
    }

    /// <summary>取得一个空闲端口。</summary>
    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>一个正在运行的服务和它的客户端。</summary>
    private sealed record TestServer(WebApplication Application, HttpClient Client) : IAsyncDisposable
    {
        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Application.DisposeAsync();
        }
    }

    /// <summary>带说明的替身参数。</summary>
    public sealed record FakeTrigger([property: Description("功能 ID")] string Id, [property: Description("是否开启")] bool Enabled);

    /// <summary>查询参数。</summary>
    public sealed record FakeQuery(bool? Active = null, int Limit = 20);

    /// <summary>计划参数。</summary>
    public sealed record FakePlan(string PlanId);

    /// <summary>覆盖各种结果和异常的替身操作，ID 取自真实路由。</summary>
    private sealed class FakeOperations : IExternalOperations
    {
        [ExternalOperation("system.status", ExternalAccessLevel.Read, "状态")]
        public object GetStatus() => new { ok = true };

        [ExternalOperation("system.version", ExternalAccessLevel.Read, "未预期的错误")]
        public object GetVersion() => throw new NotSupportedException("内部细节");

        [ExternalOperation("triggers.update", ExternalAccessLevel.Control, "回显参数")]
        public Task<FakeTrigger> UpdateAsync(FakeTrigger request) => Task.FromResult(request);

        [ExternalOperation("runs.list", ExternalAccessLevel.Read, "回显查询")]
        public FakeQuery List(FakeQuery request, CancellationToken ct) => request;

        [ExternalOperation("plans.get", ExternalAccessLevel.Read, "不存在")]
        public Task<object> GetPlanAsync(FakePlan request) => throw new KeyNotFoundException("没有计划。");

        [ExternalOperation("activity.resume", ExternalAccessLevel.Control, "没有返回数据")]
        public Task ResumeAsync() => Task.CompletedTask;

        [ExternalOperation("activity.pause", ExternalAccessLevel.Control, "状态不允许")]
        public void Pause() => throw new InvalidOperationException("没有正在运行的任务。");

        [ExternalOperation("runtime.start", ExternalAccessLevel.Control, "后台工作", StartsBackgroundWork = true)]
        public void Start()
        {
        }

        [ExternalOperation("instances.list", ExternalAccessLevel.Read, "只在主实例提供", Scope = ExternalInstanceScope.PrimaryOnly)]
        public string[] ListInstances() => [];
    }
}
