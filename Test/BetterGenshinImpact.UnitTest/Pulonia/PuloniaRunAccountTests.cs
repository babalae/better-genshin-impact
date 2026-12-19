using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>
/// 运行开始时确定运行账户：没有指定账户时按游戏里的 UID 认出账户（目录里没有的自动登记），指定账户时核验或切换。
/// 用假的切号器和不触碰游戏的租约，只验证任务服务的账户流程。
/// </summary>
public sealed class PuloniaRunAccountTests : IDisposable
{
    /// <summary>本测试独占的目录。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>读到目录里的账户：为它执行，没有任何设置；节点执行前再核验一次。</summary>
    [Fact] public async Task KnownUidRunsForThatAccount()
    {
        using var context = await TestContext.CreateAsync(_directory, myUid: "100000001");
        var alt = await context.AddAccountAsync("小号", "100000002");
        context.Switcher.GameUid = alt.Uid;
        var plan = await context.SavePlanAsync();
        var run = await context.RunAsync(plan);
        Assert.Equal(PuloniaTaskRunStatus.Succeeded, run.Status);
        Assert.Equal((alt.Id, alt.Uid), (run.AccountId, run.VerifiedUid));
        Assert.Equal(1, context.Switcher.VerifyCalls);
        // 执行器拿到的运行账户与运行记录一致（首领领奖次数按它计）
        Assert.Equal(alt.Id, Assert.Single(context.Executor.AccountIds));
        Assert.Equal(alt.Id, await context.Service.GetLatestRunAccountIdAsync());

        // 在游戏里手动换到另一个账户后直接运行，进度记在它名下
        context.Switcher.GameUid = context.MyAccount.Uid;
        Assert.Equal(context.MyAccount.Id, (await context.RunAsync(plan)).AccountId);
        Assert.Equal(context.MyAccount.Id, await context.Service.GetLatestRunAccountIdAsync());
        Assert.Equal(2, (await context.Accounts.LoadAccountsAsync()).Accounts.Count);
    }

    /// <summary>首次运行：读到的 UID 填给还没有 UID 的“我的账户”，服务器按 UID 首位推断。</summary>
    [Fact] public async Task UnknownUidFillsAccountWithoutUid()
    {
        using var context = await TestContext.CreateAsync(_directory);
        context.Switcher.GameUid = "700000001";
        var changes = 0;
        context.Accounts.AccountsChanged += (_, _) => changes++;
        var run = await context.RunAsync(await context.SavePlanAsync());
        Assert.Equal(PuloniaTaskRunStatus.Succeeded, run.Status);
        Assert.Equal(context.MyAccount.Id, run.AccountId);
        var account = Assert.Single((await context.Accounts.LoadAccountsAsync()).Accounts);
        Assert.Equal((PuloniaGenshinAccountProfile.MyAccountName, "700000001", PuloniaTaskServerTimeZone.Europe),
            (account.Name, account.Uid, account.ServerTimeZone));
        Assert.Equal(1, changes);
    }

    /// <summary>读到目录里没有的 UID、也没有空着 UID 的账户：新建“账户 尾号 1234”并为它执行；尾号重名时用完整 UID 命名。</summary>
    [Fact] public async Task UnknownUidAddsAccount()
    {
        using var context = await TestContext.CreateAsync(_directory, myUid: "100000001");
        var plan = await context.SavePlanAsync();
        context.Switcher.GameUid = "600001234";
        var first = await context.RunAsync(plan);
        context.Switcher.GameUid = "800001234";
        var second = await context.RunAsync(plan);
        var accounts = (await context.Accounts.LoadAccountsAsync()).Accounts;
        Assert.Equal(["我的账户", "账户 尾号 1234", "账户 800001234"], accounts.Select(account => account.Name));
        Assert.Equal([accounts[1].Id, accounts[2].Id], new[] { first.AccountId, second.AccountId });
        Assert.Equal([PuloniaTaskServerTimeZone.America, PuloniaTaskServerTimeZone.UtcPlus8],
            accounts.Skip(1).Select(account => account.ServerTimeZone));
    }

    /// <summary>读不到 UID：目录只有一个账户时为它执行，之后也不核验；有多个账户时停下，不执行任何节点。</summary>
    [Fact] public async Task UnreadableUidRunsOnlyWithSingleAccount()
    {
        using var context = await TestContext.CreateAsync(_directory, myUid: "100000001");
        var plan = await context.SavePlanAsync();
        var single = await context.RunAsync(plan);
        Assert.Equal(PuloniaTaskRunStatus.Succeeded, single.Status);
        Assert.Equal((context.MyAccount.Id, (string?)null), (single.AccountId, single.VerifiedUid));
        Assert.Equal(0, context.Switcher.VerifyCalls);

        await context.AddAccountAsync("小号", "100000002");
        var multiple = await context.RunAsync(plan);
        Assert.Equal(PuloniaTaskRunStatus.NeedsAttention, multiple.Status);
        Assert.StartsWith("读不到游戏里的 UID，不能确定是哪个账户。", multiple.Message);
        Assert.Null(multiple.AccountId);
        Assert.Equal(1, context.Executor.Executions);
    }

    /// <summary>执行中读到另一个 UID 时停下，后面的节点不执行。</summary>
    [Fact] public async Task ChangedUidStopsBeforeNextNode()
    {
        using var context = await TestContext.CreateAsync(_directory, myUid: "100000001");
        context.Switcher.GameUid = "100000001";
        context.Executor.OnExecute = () => context.Switcher.GameUid = "100000002";
        var run = await context.RunAsync(await context.SavePlanAsync(nodes: 2));
        Assert.Equal(PuloniaTaskRunStatus.NeedsAttention, run.Status);
        Assert.Contains("UID 不一致", run.Message);
        Assert.Equal((context.MyAccount.Id, 1), (run.AccountId, context.Executor.Executions));
    }

    /// <summary>指定账户：游戏里不是它时切换，运行记录写入核验 UID；计划的设置优先于游戏里原来登录的账户。</summary>
    [Fact] public async Task SpecifiedAccountSwitches()
    {
        using var context = await TestContext.CreateAsync(_directory);
        var target = await context.AddAccountAsync("小号", "100000002");
        context.Switcher.GameUid = "100000009";
        var run = await context.RunAsync(await context.SavePlanAsync(target.Id));
        Assert.Equal(PuloniaTaskRunStatus.Succeeded, run.Status);
        Assert.Equal((target.Id, "100000002"), (run.AccountId, run.VerifiedUid));
        Assert.Contains(run.NodeResults, result => result.TaskType == "genshin.account.prepare");
        Assert.Equal(1, context.Switcher.VerifyCalls);
        // 切换前游戏里的 UID 不会被登记为新账户
        Assert.Equal(2, (await context.Accounts.LoadAccountsAsync()).Accounts.Count);
    }

    /// <summary>指定账户：不能切换或切换失败时停下并说明，不执行任何节点，账户占用已释放。</summary>
    [Fact] public async Task SpecifiedAccountSwitchFailureNeedsAttention()
    {
        using var context = await TestContext.CreateAsync(_directory);
        var target = await context.AddAccountAsync("小号", "100000002");
        context.Switcher.GameUid = "100000009";
        context.Switcher.SwitchFailure = "登录需要验证码，请人工处理后重新运行。";
        var run = await context.RunAsync(await context.SavePlanAsync(target.Id));
        Assert.Equal(PuloniaTaskRunStatus.NeedsAttention, run.Status);
        Assert.Contains("验证码", run.Message);
        Assert.Equal(0, context.Executor.Executions);
        Assert.Null(context.Accounts.GetAccountOccupant(target.Id));
    }

    /// <summary>仅清理本测试创建的独占目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    /// <summary>一组测试共用的存储、账户服务、假切号器、游戏执行器与任务服务。</summary>
    private sealed class TestContext : IDisposable
    {
        /// <summary>临时目录中的 Pulonia 存储。</summary>
        public PuloniaTaskStore Store { get; }
        /// <summary>主实例的账户服务。</summary>
        public PuloniaAccountService Accounts { get; }
        /// <summary>假的切号器。</summary>
        public FakeSwitcher Switcher { get; } = new();
        /// <summary>需要游戏会话的假执行器。</summary>
        public GameExecutor Executor { get; } = new();
        /// <summary>任务服务。</summary>
        public PuloniaTaskService Service { get; }
        /// <summary>账户目录初始自带的“我的账户”。</summary>
        public PuloniaGenshinAccountProfile MyAccount { get; private set; } = null!;

        /// <summary>建立测试环境；租约替换为不触碰游戏的空租约。</summary>
        private TestContext(string directory)
        {
            Store = new PuloniaTaskStore(directory);
            Accounts = new PuloniaAccountService(Store, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary));
            Service = new PuloniaTaskService(Store, new PuloniaTaskBuilder(Store), [Executor], new PuloniaGameTaskCoordinator(null!),
                new TaskStopService(NullLogger<TaskStopService>.Instance), accountSwitcher: Switcher, accountService: Accounts)
            {
                GameLeaseFactory = _ => Task.FromResult(new PuloniaGameTaskLease(null!, () => { }))
            };
        }

        /// <summary>建立环境并可选地给“我的账户”填写 UID。</summary>
        public static async Task<TestContext> CreateAsync(string directory, string? myUid = null)
        {
            var context = new TestContext(directory);
            var settings = await context.Accounts.LoadAccountsAsync();
            if (myUid is not null)
            {
                settings.Accounts[0].Uid = myUid;
                settings = (await context.Accounts.SaveAccountsAsync(settings, new Dictionary<string, (string, string)>())).Settings;
            }
            context.MyAccount = settings.Accounts[0];
            return context;
        }

        /// <summary>新增一个带 UID 的账户。</summary>
        public async Task<PuloniaGenshinAccountProfile> AddAccountAsync(string name, string uid)
        {
            var settings = await Accounts.LoadAccountsAsync();
            var account = new PuloniaGenshinAccountProfile { Name = name, Uid = uid, ListText = "123****45" };
            settings.Accounts.Add(account);
            await Accounts.SaveAccountsAsync(settings, new Dictionary<string, (string, string)>());
            return account;
        }

        /// <summary>保存一份只含游戏节点的计划，默认一个节点。</summary>
        public Task<PuloniaTaskPlan> SavePlanAsync(string? accountId = null, int nodes = 1) => Store.SavePlanAsync(new PuloniaTaskPlan
        {
            Name = "账户测试", AccountId = accountId,
            RootTask = new PuloniaTask { Children = Enumerable.Range(1, nodes)
                .Select(index => new PuloniaTask { Name = "游戏任务 " + index, TaskType = GameExecutor.TaskType }).ToList() }
        });

        /// <summary>提交并等待一次运行结束。</summary>
        public async Task<PuloniaTaskRunView> RunAsync(PuloniaTaskPlan plan)
        {
            var id = await Service.EnqueueAsync(new PuloniaTaskRequest { PlanId = plan.Id });
            return await Service.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(20));
        }

        /// <summary>同步释放任务服务与存储。</summary>
        public void Dispose()
        {
            Service.DisposeAsync().AsTask().GetAwaiter().GetResult();
            Store.Dispose();
        }
    }

    /// <summary>假的切号器：游戏中的 UID 由测试设置，可模拟切换失败。</summary>
    private sealed class FakeSwitcher : IPuloniaGenshinAccountSwitcher
    {
        /// <summary>游戏当前显示的 UID；为空表示读不到。</summary>
        public string? GameUid { get; set; }
        /// <summary>需要切换时抛出的错误；为空时切换成功。</summary>
        public string? SwitchFailure { get; set; }
        /// <summary>节点核验的次数。</summary>
        public int VerifyCalls { get; private set; }

        /// <inheritdoc />
        public Task<string> PrepareAsync(GameRuntime runtime, PuloniaGenshinAccountProfile account, CancellationToken ct)
        {
            if (GameUid != account.Uid && SwitchFailure is { } failure) throw new InvalidOperationException(failure);
            GameUid = account.Uid;
            return Task.FromResult(account.Uid!);
        }

        /// <inheritdoc />
        public Task VerifyAsync(GameRuntime runtime, string expectedUid, CancellationToken ct)
        {
            VerifyCalls++;
            return GameUid == expectedUid ? Task.CompletedTask : throw new InvalidOperationException("UID 不一致。");
        }

        /// <inheritdoc />
        public Task<string?> TryReadUidAsync(GameRuntime runtime, IReadOnlyCollection<string> knownUids, CancellationToken ct)
            => Task.FromResult(GameUid);

        /// <inheritdoc />
        public Task<(string Uid, string ImagePath)> CaptureCurrentAccountAsync(GameRuntime runtime, string accountId, CancellationToken ct)
            => throw new InvalidOperationException("测试不采集图片。");
    }

    /// <summary>需要游戏会话的假执行器，记录收到的运行账户。</summary>
    private sealed class GameExecutor : IPuloniaTaskExecutor
    {
        /// <summary>任务类型。</summary>
        public const string TaskType = "test.game";
        /// <summary>执行次数。</summary>
        public int Executions { get; private set; }
        /// <summary>每次执行时的附加动作，例如模拟执行中换了账户。</summary>
        public Action? OnExecute { get; set; }
        /// <summary>每次执行收到的运行账户 ID。</summary>
        public List<string?> AccountIds { get; } = [];
        /// <inheritdoc />
        public IReadOnlyList<PuloniaTaskDefinition> Definitions { get; } = [new()
        {
            TaskType = TaskType, RequiresGameSession = true,
            ParameterSchema = new JObject { ["type"] = "object", ["additionalProperties"] = true }
        }];
        /// <inheritdoc />
        public Task<PuloniaTaskOutcome> ExecuteAsync(PuloniaTaskPreparedTask task, PuloniaTaskExecutionContext context, CancellationToken ct)
        {
            Executions++;
            AccountIds.Add(context.AccountId);
            OnExecute?.Invoke();
            return Task.FromResult(PuloniaTaskOutcome.Success("完成"));
        }
    }
}
