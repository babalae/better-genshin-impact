using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.ExternalAccess;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Events;
using BetterGenshinImpact.Service.ExternalAccess.Http;
using BetterGenshinImpact.Service.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.ServiceTests.ExternalAccess;

/// <summary>用真实的本机端口检查鉴权、参数合并、错误格式、事件流和 MCP。操作本身使用替身。</summary>
public sealed class ExternalWebServerTests : IDisposable
{
    /// <summary>令牌文件所在的临时目录。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-external-" + Guid.NewGuid().ToString("N"));

    /// <summary>受限令牌的权限。</summary>
    private readonly ExternalAccessConfig _config = new();

    /// <summary>访问令牌。</summary>
    private readonly ExternalAccessTokenService _tokens;

    /// <summary>事件中心。</summary>
    private readonly ExternalEventHub _events = new();

    public ExternalWebServerTests()
    {
        _tokens = new ExternalAccessTokenService(Path.Combine(_directory, "token.json"), _config);
        _tokens.EnsureTokens();
    }

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(_directory, true);

    /// <summary>没有令牌、令牌错误时拒绝；重新生成后旧令牌立即失效。</summary>
    [Fact]
    public async Task Token_ShouldBeRequiredAndReplaceable()
    {
        await using var server = await StartAsync();
        using var anonymous = new HttpClient { BaseAddress = server.Client.BaseAddress };
        var response = await anonymous.GetAsync("scripts");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ExternalErrorCodes.Unauthorized, await ReadErrorCodeAsync(response));
        // 只有日志 WebSocket 接受地址中的令牌
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"scripts?access_token={_tokens.GetToken(ExternalAccessTokenKind.Full)}")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await server.Client.GetAsync("scripts")).StatusCode);
        _tokens.RegenerateToken(ExternalAccessTokenKind.Limited);
        Assert.Equal(HttpStatusCode.OK, (await server.Client.GetAsync("scripts")).StatusCode);
        _tokens.RegenerateToken(ExternalAccessTokenKind.Full);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Client.GetAsync("scripts")).StatusCode);
    }

    /// <summary>受限令牌默认除了退出软件都能用；改变权限后立即生效，MCP 中看不到也不能调用没有权限的工具。</summary>
    [Fact]
    public async Task LimitedToken_ShouldFollowConfiguredPermissions()
    {
        await using var server = await StartAsync();
        server.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _tokens.GetToken(ExternalAccessTokenKind.Limited));
        Assert.Equal(HttpStatusCode.OK, (await server.Client.GetAsync("scripts")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await server.Client.PostAsync("activity/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await server.Client.PostAsync("input", null)).StatusCode);
        var denied = await server.Client.PostAsync("system/shutdown", null);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(ExternalErrorCodes.Forbidden, await ReadErrorCodeAsync(denied));

        _config.LimitedTokenCanOperateGame = false;
        _config.LimitedTokenCanManageSoftware = false;
        _config.LimitedTokenCanShutdown = true;
        Assert.Equal(HttpStatusCode.Forbidden, (await server.Client.PostAsync("input", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await server.Client.PostAsync("system/shutdown", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await server.Client.GetAsync("/ws/v1/logs")).StatusCode);

        var tools = (await CallMcpAsync(server.Client, "tools/list", new JsonObject()))["tools"]!.AsArray().Select(item => (string)item!["name"]!).ToArray();
        Assert.Contains("system_shutdown", tools);
        Assert.DoesNotContain("input_perform", tools);
        await Assert.ThrowsAsync<InvalidOperationException>(() => CallMcpAsync(server.Client, "tools/call",
            new JsonObject { ["name"] = "input_perform", ["arguments"] = new JsonObject() }));
    }

    /// <summary>拒绝非本机 Host，允许网页跨域调用。</summary>
    [Fact]
    public async Task HostAndCors_ShouldBeChecked()
    {
        await using var server = await StartAsync();
        using var rebinding = new HttpRequestMessage(HttpMethod.Get, "scripts");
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
    }

    /// <summary>端口被占用时报错，由界面提示用户换一个端口。</summary>
    [Fact]
    public async Task OccupiedPort_ShouldFail()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var occupied = ((IPEndPoint)listener.LocalEndpoint).Port;
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateServer().StartAsync(occupied, default));
    }

    /// <summary>切换开关时在同一端口重新监听：停止时主动结束事件流，关闭的接入方式不再提供。</summary>
    [Fact]
    public async Task SamePort_ShouldBeReusableAfterStop()
    {
        var port = GetFreePort();
        var first = await CreateServer().StartAsync(port, default);
        using var client = new HttpClient { BaseAddress = GetBaseAddress(port) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _tokens.GetToken(ExternalAccessTokenKind.Full));
        using var stream = await client.GetAsync("events", HttpCompletionOption.ResponseHeadersRead);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await first.StopAsync(timeout.Token);
        await first.DisposeAsync();
        Assert.False(timeout.IsCancellationRequested);

        await using var second = await CreateServer(new ExternalAccessFeatures(true, false, false)).StartAsync(port, default);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("scripts")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(new Uri(client.BaseAddress!, "/mcp"), null)).StatusCode);
    }

    /// <summary>事件以 SSE 推送，令牌没有权限查看的不推送。</summary>
    [Fact]
    public async Task Events_ShouldBeStreamed()
    {
        _config.LimitedTokenCanChangeSettings = false;
        await using var server = await StartAsync();
        server.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _tokens.GetToken(ExternalAccessTokenKind.Limited));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await server.Client.GetAsync("events", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        Assert.Equal(": connected", await reader.ReadLineAsync(timeout.Token));
        await reader.ReadLineAsync(timeout.Token);

        _events.Publish("data.changed", new { kind = "settings" }, permissions: ExternalPermission.Settings);
        _events.Publish("account.changed", new { state = "ready" }, "acc_1");
        Assert.Equal("event: account.changed", await reader.ReadLineAsync(timeout.Token));
        var data = JsonNode.Parse((await reader.ReadLineAsync(timeout.Token))!["data: ".Length..])!;
        Assert.Equal("acc_1", (string?)data["account"]);
        Assert.Equal("ready", (string?)data["data"]!["state"]);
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

    /// <summary>MCP 提供令牌有权限的全部操作，错误内容与 HTTP 相同。</summary>
    [Fact]
    public async Task Mcp_ShouldExposeOperations()
    {
        await using var server = await StartAsync();
        var tools = await CallMcpAsync(server.Client, "tools/list", new JsonObject());
        var tool = tools["tools"]!.AsArray().Single(item => (string?)item!["name"] == "triggers_update")!;
        Assert.Equal(["id", "enabled"], tool["inputSchema"]!["required"]!.AsArray().Select(item => (string)item!));
        Assert.Contains(tools["tools"]!.AsArray(), item => (string?)item!["name"] == "plans_get");

        var result = await CallMcpAsync(server.Client, "tools/call", new JsonObject
        {
            ["name"] = "triggers_update", ["arguments"] = new JsonObject { ["id"] = "auto_pick", ["enabled"] = true }
        });
        Assert.Contains("auto_pick", (string)result["content"]![0]!["text"]!);

        var error = await CallMcpAsync(server.Client, "tools/call", new JsonObject
        {
            ["name"] = "activity_pause", ["arguments"] = new JsonObject()
        });
        Assert.True((bool)error["isError"]!);
        Assert.Contains(ExternalErrorCodes.OperationFailed, (string)error["content"]![0]!["text"]!);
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
    private ExternalWebServer CreateServer(ExternalAccessFeatures? features = null) => new(
        features ?? new ExternalAccessFeatures(true, true, true), _tokens,
        new ExternalOperationRegistry([new FakeOperations()], NullLogger<ExternalOperationRegistry>.Instance),
        _events, new ExternalLogWebSocketHandler(new LogHub(), FakeAccountCatalog.CreateFinder()));

    /// <summary>启动服务并建立带令牌的客户端。</summary>
    private async Task<TestServer> StartAsync()
    {
        var port = GetFreePort();
        var application = await CreateServer().StartAsync(port, default);
        var client = new HttpClient { BaseAddress = GetBaseAddress(port) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _tokens.GetToken(ExternalAccessTokenKind.Full));
        return new TestServer(application, client);
    }

    /// <summary>接口的根地址。</summary>
    private static Uri GetBaseAddress(int port) => new($"http://127.0.0.1:{port}/api/v1/");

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
        [ExternalOperation("scripts.list", ExternalEffect.Read, "正常的结果", Permission = ExternalPermission.Tasks)]
        public object ListScripts() => new { ok = true };

        [ExternalOperation("system.version", ExternalEffect.Read, "未预期的错误", Permission = ExternalPermission.Basic)]
        public object GetVersion() => throw new NotSupportedException("内部细节");

        [ExternalOperation("triggers.update", ExternalEffect.Control, "回显参数", Permission = ExternalPermission.Settings)]
        public Task<FakeTrigger> UpdateAsync(FakeTrigger request) => Task.FromResult(request);

        [ExternalOperation("runs.list", ExternalEffect.Read, "回显查询", Permission = ExternalPermission.Basic)]
        public FakeQuery List(FakeQuery request, CancellationToken ct) => request;

        [ExternalOperation("plans.get", ExternalEffect.Read, "不存在", Permission = ExternalPermission.Plans)]
        public Task<object> GetPlanAsync(FakePlan request) => throw new KeyNotFoundException("没有计划。");

        [ExternalOperation("activity.resume", ExternalEffect.Control, "没有返回数据", Permission = ExternalPermission.Tasks)]
        public Task ResumeAsync() => Task.CompletedTask;

        [ExternalOperation("activity.pause", ExternalEffect.Control, "状态不允许", Permission = ExternalPermission.Tasks)]
        public void Pause() => throw new InvalidOperationException("没有正在运行的任务。");

        [ExternalOperation("input.perform", ExternalEffect.Manage, "操作键鼠", Permission = ExternalPermission.Game)]
        public void PerformInput()
        {
        }

        [ExternalOperation("system.shutdown", ExternalEffect.Manage, "退出软件", Permission = ExternalPermission.Shutdown)]
        public void Shutdown()
        {
        }

        [ExternalOperation("runtime.start", ExternalEffect.Control, "后台工作", Permission = ExternalPermission.Game, StartsBackgroundWork = true)]
        public void Start()
        {
        }
    }
}
