using System.ComponentModel;
using System.Reflection;
using System.Text.Json.Nodes;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.Agent;
using BetterGenshinImpact.Service.Agent.Model;
using BetterGenshinImpact.Service.Agent.Tools;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Operations;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.Service.Logging;
using BetterGenshinImpact.UnitTest.ServiceTests.ExternalAccess;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Agent;

/// <summary>助手测试的运行环境：真实的设置和战斗队伍操作、几个模拟的操作和一个按脚本回复的模型。</summary>
internal sealed class AgentTestEnvironment : IDisposable
{
    /// <summary>测试账号的 UID。</summary>
    public const string Uid = "123456789";

    /// <summary>测试账号的名称。</summary>
    public const string AccountName = "小号甲";

    /// <summary>测试账号的 ID。</summary>
    public const string AccountId = "acc_0000000000000001";

    /// <summary>另一个账号的名称，只在用例要求时存在。</summary>
    public const string OtherName = "小号乙";

    /// <summary>另一个账号的 ID。</summary>
    public const string OtherId = "acc_0000000000000002";

    /// <summary>对话保存目录。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-agent-" + Guid.NewGuid().ToString("N"));

    /// <summary>对外操作。</summary>
    private readonly ExternalOperationDispatcher _operations;

    /// <summary>账号目录。</summary>
    private readonly IPuloniaAccountService _accounts;

    /// <summary>配置。</summary>
    public AllConfig Config { get; } = new();

    /// <summary>对话使用的模型。</summary>
    public LlmModel Model { get; } = new() { Name = "test", SupportsTools = true };

    /// <summary>模拟的操作。</summary>
    public FakeOperations Operations { get; }

    /// <summary>模拟的模型。</summary>
    public ScriptedChatClient Client { get; } = new();

    /// <summary>对话文件。</summary>
    public AgentConversationStore Store { get; }

    /// <summary>任务计划和战斗队伍的存储。</summary>
    public PuloniaTaskStore TaskStore { get; }

    /// <summary>被测试的服务。</summary>
    public AgentService Service { get; }

    /// <summary>窗口当前的账号。</summary>
    public string CurrentAccountId { get; set; } = AccountId;

    /// <param name="hasOtherAccount">是否有第二个账号。</param>
    public AgentTestEnvironment(bool hasOtherAccount = false)
    {
        PuloniaGenshinAccountProfile[] profiles = [new() { Id = AccountId, Name = AccountName, Uid = Uid }, new() { Id = OtherId, Name = OtherName }];
        _accounts = FakeAccountCatalog.Create(hasOtherAccount ? profiles : profiles[..1]);
        Operations = new FakeOperations(_accounts);
        TaskStore = new PuloniaTaskStore(Path.Combine(_directory, "Pulonia"));
        var configs = new MemoryConfigService(Config);
        _operations = new ExternalOperationDispatcher(new ExternalOperationRegistry(
                [Operations, new SettingsOperations(configs, configs), new CombatTeamOperations(TaskStore)], NullLogger<ExternalOperationRegistry>.Instance),
            null!, new ExternalAccountFinder(_accounts), NullLogger<ExternalOperationDispatcher>.Instance).WithDefaultAccount(() => CurrentAccountId);
        Store = new AgentConversationStore(_directory, NullLogger<AgentConversationStore>.Instance);
        AddModel(Model);
        // 多数用例检查确认流程；自动模式的用例自己切换
        Config.AgentConfig.Mode = AgentPermissionMode.Confirm;
        Service = CreateService();
    }

    /// <summary>加入一个供应商和它的模型。</summary>
    /// <returns>用来选择这个模型。</returns>
    public LlmModelReference AddModel(LlmModel model)
    {
        var provider = new LlmProvider { Endpoint = "http://127.0.0.1:1/v1", Models = [model] };
        Config.LlmConfig.Providers.Add(provider);
        return new LlmModelReference(provider.Id, model.Name);
    }

    /// <summary>建立服务，再次调用相当于重启软件。</summary>
    /// <param name="createClient">创建模型客户端；为空时使用模拟的模型。</param>
    public AgentService CreateService(Func<LlmConnection, IChatClient>? createClient = null)
    {
        var privacy = new AgentPrivacyFilter(_accounts, Config);
        var images = new AgentImageStore();
        var toolbox = new AgentToolbox(() => _operations, privacy, images, _directory, () => null!, NullLogger<ExternalOperationRegistry>.Instance);
        var gameLog = new AgentGameLog(new LogHub(), _ => true, NullLogger<AgentGameLog>.Instance);
        return new AgentService(Config, toolbox, new AgentApprovalDescriber(() => _operations), CreateUndo(), privacy, images,
            new AgentRunTracker(() => _operations, gameLog), gameLog, Store,
            createClient ?? (_ => Client), NullLogger<AgentService>.Instance);
    }

    /// <summary>建立撤销服务。</summary>
    public AgentChangeUndo CreateUndo() => new(() => _operations, TaskStore, NullLogger<AgentChangeUndo>.Instance);

    /// <inheritdoc />
    public void Dispose()
    {
        TaskStore.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }

        // 服务会把模型的异常写成提示，这里确认不是对话记录本身有问题
        Assert.Null(Client.HistoryError);
    }

    /// <summary>模拟的操作，记录执行过什么。</summary>
    /// <param name="accounts">账号目录。</param>
    public sealed class FakeOperations(IPuloniaAccountService accounts) : IExternalOperations
    {
        /// <summary>执行过的操作。</summary>
        public List<string> Calls { get; } = [];

        /// <summary>执行查询时额外做的事，用来在执行中途停止。</summary>
        public Func<CancellationToken, Task>? OnStatus { get; set; }

        /// <summary>查询状态。</summary>
        [ExternalOperation("system.status", ExternalEffect.Read, "取得状态", Permission = ExternalPermission.Basic)]
        public async Task<string> GetStatusAsync(CancellationToken ct)
        {
            Calls.Add("status");
            await (OnStatus?.Invoke(ct) ?? Task.CompletedTask);
            return $"账号 {AccountName}，UID {Uid}，没有任务在运行";
        }

        /// <summary>截取画面，每次的内容不同。</summary>
        [ExternalOperation("runtime.screenshot", ExternalEffect.Read, "截取画面", Permission = ExternalPermission.Game)]
        public ExternalImage Capture()
        {
            Calls.Add("screenshot");
            return new ExternalImage([0xFF, 0xD8, (byte)Calls.Count], "image/jpeg");
        }

        /// <summary>列出账号。</summary>
        [ExternalOperation("accounts.list", ExternalEffect.Read, "列出账号", Permission = ExternalPermission.Basic)]
        public async Task<IEnumerable<object>> ListAccountsAsync()
            => (await accounts.LoadAccountsAsync()).Accounts.Select(account => new { account.Id, account.Name });

        /// <summary>列出计划。</summary>
        [ExternalOperation("plans.list", ExternalEffect.Read, "列出计划", Permission = ExternalPermission.Tasks)]
        public PlanListDto ListPlans() => new([new PlanDto("pln_1", "每日任务", null, default, 1)], []);

        /// <summary>运行计划。</summary>
        [ExternalOperation("runs.start", ExternalEffect.Control, "运行一个计划", Permission = ExternalPermission.Tasks)]
        public string Start(FakeStartRequest request)
        {
            Calls.Add("start " + request.PlanId);
            return "已开始";
        }

        /// <summary>删除计划。</summary>
        [ExternalOperation("plans.delete", ExternalEffect.Manage, "删除一个计划", Permission = ExternalPermission.Plans)]
        public void Delete(FakeStartRequest request) => Calls.Add("delete " + request.PlanId);
    }

    /// <summary>模拟操作的参数。</summary>
    /// <param name="PlanId">计划 ID。</param>
    public sealed record FakeStartRequest([property: Description("计划 ID，取自 plans.list")] string PlanId);
}

/// <summary>按预先写好的内容逐次回复的模型，并像真实服务一样检查对话记录是否完整。</summary>
internal sealed class ScriptedChatClient : IChatClient
{
    /// <summary>还没有使用的回复。</summary>
    private readonly Queue<Func<CancellationToken, IAsyncEnumerable<AIContent>>> _replies = new();

    /// <summary>每次请求收到的对话记录。</summary>
    public List<IReadOnlyList<ChatMessage>> Requests { get; } = [];

    /// <summary>最近一次请求的选项。</summary>
    public ChatOptions? Options { get; private set; }

    /// <summary>对话记录中发现的问题。</summary>
    public string? HistoryError { get; private set; }

    /// <summary>添加一次回复。</summary>
    public ScriptedChatClient Reply(params AIContent[] contents)
    {
        _replies.Enqueue(_ => contents.ToAsyncEnumerable());
        return this;
    }

    /// <summary>添加一次由代码生成的回复。</summary>
    public ScriptedChatClient Reply(Func<CancellationToken, IAsyncEnumerable<AIContent>> reply)
    {
        _replies.Enqueue(reply);
        return this;
    }

    /// <summary>建立一次工具调用。</summary>
    public static FunctionCallContent Call(string id, string name, params (string Name, object? Value)[] arguments)
        => new(id, name, arguments.ToDictionary(item => item.Name, item => item.Value));

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var received = messages.ToArray();
        Requests.Add(received);
        Options = options;
        HistoryError ??= FindHistoryError(received) ?? (_replies.Count == 0 ? "模型被多请求了一次" : null);
        var id = Guid.NewGuid().ToString("N");
        await foreach (var content in _replies.Dequeue()(cancellationToken))
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, [content]) { MessageId = id, ResponseId = id };
        }
    }

    /// <inheritdoc />
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken);

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    /// <inheritdoc />
    public void Dispose()
    {
    }

    /// <summary>每个调用都要有且只有一个结果，并且紧跟在调用之后；不能出现只供框架使用的确认内容。</summary>
    private static string? FindHistoryError(ChatMessage[] messages)
    {
        var waiting = new HashSet<string>();
        var seen = new HashSet<string>();
        foreach (var message in messages)
        {
            if (waiting.Count > 0 && message.Role != ChatRole.Tool)
            {
                return "调用之后没有紧跟结果";
            }

            foreach (var content in message.Contents)
            {
                var error = content switch
                {
                    FunctionCallContent call => seen.Add(call.CallId) && waiting.Add(call.CallId) ? null : $"重复的调用 {call.CallId}",
                    FunctionResultContent result => waiting.Remove(result.CallId) ? null : $"多余的结果 {result.CallId}",
                    ToolApprovalRequestContent or ToolApprovalResponseContent => "确认内容不应发给模型",
                    _ => null
                };
                if (error is not null)
                {
                    return error;
                }
            }
        }

        return waiting.Count == 0 ? null : "有调用没有结果";
    }
}
