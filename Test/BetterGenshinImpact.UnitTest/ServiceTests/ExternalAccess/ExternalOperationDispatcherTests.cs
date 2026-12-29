using System.Text.Json.Nodes;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.ServiceTests.ExternalAccess;

/// <summary>检查操作入口怎样找到账号，以及在哪里执行操作。</summary>
public sealed class ExternalOperationDispatcherTests
{
    /// <summary>记录游戏在哪里执行了什么。</summary>
    private readonly FakeHost _host = new();

    /// <summary>三个账号，后两个同名。</summary>
    private readonly ExternalAccountFinder _finder = FakeAccountCatalog.CreateFinder(("大号", "100000001"), ("小号", "100000002"), ("小号", null));

    /// <summary>被测试的入口。</summary>
    private readonly ExternalOperationDispatcher _dispatcher;

    public ExternalOperationDispatcherTests()
    {
        _dispatcher = new ExternalOperationDispatcher(new ExternalOperationRegistry([new FakeOperations()], NullLogger<ExternalOperationRegistry>.Instance),
            _host, _finder, NullLogger<ExternalOperationDispatcher>.Instance);
    }

    /// <summary>账号可以写名称、UID 或 ID；不写时使用第一个，AI 助手则使用窗口当前的账号。</summary>
    [Theory]
    [InlineData(null, "acc_1", "acc_2")]
    [InlineData(" ", "acc_1", "acc_2")]
    [InlineData(" 大号 ", "acc_1", "acc_1")]
    [InlineData("100000002", "acc_2", "acc_2")]
    [InlineData("acc_3", "acc_3", "acc_3")]
    public async Task Account_ShouldBeFound(string? text, string expected, string expectedByAssistant)
    {
        var arguments = new JsonObject { ["account"] = text, ["value"] = "a" };
        Assert.Equal($"{expected} a", await _dispatcher.InvokeAsync("settings.get", arguments));
        Assert.Equal($"{expectedByAssistant} a", await _dispatcher.WithDefaultAccount(() => "acc_2").InvokeAsync("settings.get", arguments));
        Assert.Empty(_host.Calls);
    }

    /// <summary>找不到或有多个同名账号时说明原因；与账号无关的操作不接受账号。</summary>
    [Theory]
    [InlineData("settings.get", "没有", ExternalErrorCodes.NotFound)]
    [InlineData("settings.get", "小号", ExternalErrorCodes.InvalidArgument)]
    [InlineData("system.version", "大号", ExternalErrorCodes.InvalidArgument)]
    public async Task InvalidAccount_ShouldFail(string operation, string account, string code)
        => await AssertErrorAsync(code, operation, account);

    /// <summary>需要游戏的操作在账号的游戏所在的地方执行；没有打开时报错，启动任务则先打开。</summary>
    [Fact]
    public async Task GameOperations_ShouldRunWhereGameIs()
    {
        await AssertErrorAsync(ExternalErrorCodes.RuntimeNotRunning, "activity.stop", "acc_3");
        Assert.Empty(_host.Calls);

        await _dispatcher.InvokeAsync("soloRuns.start", new JsonObject { ["account"] = "acc_3", ["value"] = "a" });
        await _dispatcher.InvokeAsync("activity.stop", new JsonObject { ["account"] = "acc_3" });
        Assert.Equal(["打开 acc_3", "acc_3 soloRuns.start {\"value\":\"a\"}", "acc_3 activity.stop {}"], _host.Calls);
    }

    /// <summary>为多个账号执行时保持填写的顺序，去掉重复的。</summary>
    [Fact]
    public async Task Accounts_ShouldKeepOrder()
        => Assert.Equal(["acc_3", "acc_1"], (await _finder.FindAllAsync(["acc_3", "大号", "100000001"])).Select(account => account.Id));

    /// <summary>确认操作以指定错误码失败。</summary>
    private async Task AssertErrorAsync(string code, string operation, string account)
        => Assert.Equal(code, (await Assert.ThrowsAsync<ExternalAccessException>(
            () => _dispatcher.InvokeAsync(operation, new JsonObject { ["account"] = account }))).Code);

    /// <summary>参数。</summary>
    public sealed record FakeRequest(string? Value = null);

    /// <summary>几种不同范围的操作。</summary>
    private sealed class FakeOperations : IExternalOperations
    {
        [ExternalOperation("system.version", ExternalAccessLevel.Read, "与账号无关")]
        public string GetVersion() => "1";

        [ExternalOperation("settings.get", ExternalAccessLevel.Read, "账号的数据")]
        public string Get(FakeRequest request, ExternalAccount account) => $"{account.Id} {request.Value}";

        [ExternalOperation("activity.stop", ExternalAccessLevel.Control, "需要游戏", RunsInGame = true)]
        public void Stop() => throw new NotSupportedException();

        [ExternalOperation("soloRuns.start", ExternalAccessLevel.Control, "先打开游戏", RunsInGame = true, OpensGame = true)]
        public void Start(FakeRequest request) => throw new NotSupportedException();
    }

    /// <summary>记录操作的游戏。</summary>
    private sealed class FakeHost : IAccountOperationHost
    {
        /// <summary>打开着的账号。</summary>
        private readonly HashSet<string> _opened = [];

        /// <summary>执行过的操作。</summary>
        public List<string> Calls { get; } = [];

        /// <inheritdoc />
        public bool IsOpen(string accountId) => _opened.Contains(accountId);

        /// <inheritdoc />
        public Task PrepareToStartAsync(string accountId, CancellationToken ct)
        {
            Calls.Add("打开 " + accountId);
            _opened.Add(accountId);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<object?> InvokeAsync(string accountId, ExternalOperation operation, JsonObject arguments, CancellationToken ct)
        {
            Calls.Add($"{accountId} {operation.Id} {arguments.ToJsonString()}");
            return Task.FromResult<object?>(null);
        }
    }
}
