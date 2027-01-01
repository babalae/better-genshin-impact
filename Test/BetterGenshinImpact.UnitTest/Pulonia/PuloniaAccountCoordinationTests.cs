using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>
/// 跨实例的账号协调：账号占用、占用阻止删除账号、同一账号不能同时在两个实例运行。每个实例各用一个指向同一目录的存储对象，模拟不同进程；
/// 游戏节点用假的切号器和不触碰游戏的租约。
/// </summary>
public sealed class PuloniaAccountCoordinationTests : IDisposable
{
    /// <summary>网页版云原神实例 a 的实例键。</summary>
    private const string KeyA = "webview:a";

    /// <summary>等待运行结束或条件成立的上限。</summary>
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(20);

    /// <summary>本测试独占的目录，不接触用户真实数据。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>账号占用同一时刻只有一个持有者：其他实例取不到并读到持有者，释放后可以重新取得。</summary>
    [Fact] public async Task AccountOccupancyIsExclusiveUntilReleased()
    {
        using var primaryStore = new PuloniaTaskStore(_directory);
        using var otherStore = new PuloniaTaskStore(_directory);
        var account = (await primaryStore.LoadAccountSettingsAsync()).Accounts[0];
        Assert.Null(primaryStore.GetAccountOccupant(account.Id));

        // 1. 网页版云原神 a 的运行取得占用
        var runId = PuloniaId.NewRunId(DateTimeOffset.Now);
        var held = otherStore.TryAcquireAccountOccupancy(account.Id, Owner(KeyA, runId), out var none);
        Assert.NotNull(held);
        Assert.Null(none);

        // 2. 主实例取不到，并读到持有者
        Assert.Null(primaryStore.TryAcquireAccountOccupancy(account.Id, Owner(PuloniaInstanceKey.Primary, null), out var occupant));
        Assert.Equal((KeyA, runId), (occupant?.InstanceKey, occupant?.RunId));
        Assert.Equal(KeyA, primaryStore.GetAccountOccupant(account.Id)?.InstanceKey);
        Assert.Equal($"网页版云原神（运行 {runId}）", PuloniaAccountService.DescribeOccupant(occupant!));

        // 3. 释放后文件仍在，但不再算占用，主实例可以取得
        held!.Dispose();
        Assert.Null(primaryStore.GetAccountOccupant(account.Id));
        using var next = primaryStore.TryAcquireAccountOccupancy(account.Id, Owner(PuloniaInstanceKey.Primary, null), out _);
        Assert.NotNull(next);
    }

    /// <summary>账号正被运行占用时拒绝删除，目录不保存；占用释放后可以删除。</summary>
    [Fact] public async Task OccupiedAccountCannotBeRemoved()
    {
        using var primaryStore = new PuloniaTaskStore(_directory);
        using var otherStore = new PuloniaTaskStore(_directory);
        var accounts = Accounts(primaryStore, PuloniaInstanceKey.Primary);
        var alt = await AddAccountAsync(accounts, "乙", "100000002");
        var held = otherStore.TryAcquireAccountOccupancy(alt.Id, Owner(KeyA, PuloniaId.NewRunId(DateTimeOffset.Now)), out _);
        Assert.NotNull(held);

        // 1. 占用期间：删除前检查与保存都拒绝
        Assert.Contains("正在网页版云原神", await accounts.CheckAccountRemovalAsync(alt.Id));
        var settings = await accounts.LoadAccountsAsync();
        settings.Accounts.RemoveAll(account => account.Id == alt.Id);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            accounts.SaveAccountsAsync(settings, new Dictionary<string, (string, string)>()));
        Assert.Contains("请等它结束后再删除", error.Message);
        Assert.Equal(2, (await accounts.LoadAccountsAsync()).Accounts.Count);

        // 2. 释放后可以删除
        held!.Dispose();
        Assert.Null(await accounts.CheckAccountRemovalAsync(alt.Id));
        await accounts.SaveAccountsAsync(settings, new Dictionary<string, (string, string)>());
        Assert.Single((await accounts.LoadAccountsAsync()).Accounts);
    }

    /// <summary>“管理账号”窗口列出定时或快捷键会为该账号运行的计划：普通计划在前、一条龙在后，同类按名称排序。</summary>
    [Fact] public async Task PlansTriggeredForAccountAreListedByPurposeAndName()
    {
        using var store = new PuloniaTaskStore(_directory);
        var accounts = Accounts(store, PuloniaInstanceKey.Primary);
        var my = (await accounts.LoadAccountsAsync()).Accounts[0];
        var alt = await AddAccountAsync(accounts, "乙", "100000002");
        var dragon = await SaveAsync("乙的一条龙", PuloniaTaskPlanPurpose.OneDragon, alt.Id);
        var second = await SaveAsync("乙计划B", PuloniaTaskPlanPurpose.General, alt.Id);
        var first = await SaveAsync("乙计划A", PuloniaTaskPlanPurpose.General, my.Id, alt.Id);
        await SaveAsync("没有选择账号", PuloniaTaskPlanPurpose.General);

        Assert.Equal([first, second, dragon], (await accounts.ListPlansTriggeredForAccountAsync(alt.Id)).Select(usage => usage.PlanId));
        Assert.Equal(first, Assert.Single(await accounts.ListPlansTriggeredForAccountAsync(my.Id)).PlanId);

        async Task<string> SaveAsync(string name, PuloniaTaskPlanPurpose purpose, params string[] accountIds)
            => (await store.SavePlanAsync(new PuloniaTaskPlan
            {
                Name = name, Purpose = purpose, Triggers = [new PuloniaTaskTrigger { Accounts = [.. accountIds] }]
            })).Id;
    }

    /// <summary>
    /// 两个实例登录同一账号：先开始的运行持有账号占用，另一个实例的运行不等待、不排队，直接进入待处理且不执行任何节点；
    /// 先开始的运行结束后，另一个实例可以正常运行（A7）。
    /// </summary>
    [Fact] public async Task SameAccountCannotRunOnTwoInstancesAtOnce()
    {
        using var primaryStore = new PuloniaTaskStore(_directory);
        using var otherStore = new PuloniaTaskStore(_directory);
        var primaryAccounts = Accounts(primaryStore, PuloniaInstanceKey.Primary);
        var my = (await primaryAccounts.LoadAccountsAsync()).Accounts[0];
        var blocking = new GameExecutor { Block = true };
        var otherExecutor = new GameExecutor();
        await using var primary = Service(primaryStore, primaryAccounts, blocking, new FakeSwitcher());
        await using var other = Service(otherStore, Accounts(otherStore, KeyA), otherExecutor, new FakeSwitcher());
        var plan = await primaryStore.SavePlanAsync(GamePlan());

        // 1. 主实例开始运行，持有“我的账号”的占用
        var first = await primary.EnqueueAsync(new PuloniaTaskRequest { PlanId = plan.Id });
        await blocking.Entered.Task.WaitAsync(WaitLimit);
        Assert.Equal(PuloniaInstanceKey.Primary, primaryStore.GetAccountOccupant(my.Id)?.InstanceKey);

        // 2. 网页版云原神 a 为同一账号运行：进入待处理，说明账号正在哪里运行
        var refused = await RunAsync(other, new PuloniaTaskRequest { PlanId = plan.Id });
        Assert.Equal(PuloniaTaskRunStatus.NeedsAttention, refused.Status);
        Assert.Contains("正在本机", refused.Message);
        Assert.Contains("同一账号不能同时在两处运行", refused.Message);
        Assert.Equal(0, otherExecutor.Executions);

        // 3. 主实例结束并释放占用后，网页版云原神 a 可以运行
        blocking.Release.SetResult();
        Assert.Equal(PuloniaTaskRunStatus.Succeeded, (await primary.WaitForCompletionAsync(first).WaitAsync(WaitLimit)).Status);
        await WaitUntilAsync(() => primaryStore.GetAccountOccupant(my.Id) is null);
        var accepted = await RunAsync(other, new PuloniaTaskRequest { PlanId = plan.Id });
        Assert.Equal((PuloniaTaskRunStatus.Succeeded, KeyA), (accepted.Status, accepted.Instance));
        Assert.Equal(1, otherExecutor.Executions);
    }

    /// <summary>仅清理本测试创建的独占目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    /// <summary>占用文件中写入的持有者。</summary>
    /// <param name="instanceKey">持有者实例键</param>
    /// <param name="runId">占用账号的运行 ID；测试切换时为空</param>
    private static PuloniaLockOwner Owner(string instanceKey, string? runId) => new()
        { InstanceKey = instanceKey, RunId = runId, ProcessId = Environment.ProcessId, StartedAt = DateTimeOffset.UtcNow };

    /// <summary>指定实例的账号服务。</summary>
    /// <param name="store">该实例的存储对象</param>
    /// <param name="instanceKey">实例键</param>
    private static PuloniaAccountService Accounts(PuloniaTaskStore store, string instanceKey)
        => new(store, new PuloniaInstanceKeyProvider(instanceKey));

    /// <summary>新增一个带 UID 和登录资料的账号。</summary>
    /// <param name="accounts">账号服务</param>
    /// <param name="name">账号名称</param>
    /// <param name="uid">UID</param>
    private static async Task<PuloniaGenshinAccountProfile> AddAccountAsync(PuloniaAccountService accounts, string name, string uid)
    {
        var settings = await accounts.LoadAccountsAsync();
        var account = new PuloniaGenshinAccountProfile { Name = name, Uid = uid, ListText = "123****45" };
        settings.Accounts.Add(account);
        await accounts.SaveAccountsAsync(settings, new Dictionary<string, (string, string)>());
        return account;
    }

    /// <summary>只含一个游戏节点的计划。</summary>
    private static PuloniaTaskPlan GamePlan() => new()
    {
        Name = "占用测试",
        RootTask = new PuloniaTask { Children = [new PuloniaTask { Name = "游戏任务", TaskType = GameExecutor.TaskType }] }
    };

    /// <summary>建立某个实例的任务服务；租约替换为不触碰游戏的空租约。</summary>
    /// <param name="store">该实例的存储对象</param>
    /// <param name="accounts">该实例的账号服务，决定实例键</param>
    /// <param name="executor">游戏节点执行器</param>
    /// <param name="switcher">假的切号器</param>
    private static PuloniaTaskService Service(PuloniaTaskStore store, PuloniaAccountService accounts, GameExecutor executor,
        FakeSwitcher switcher)
        => new(store, new PuloniaTaskBuilder(store), [executor], new PuloniaGameTaskCoordinator(null!),
            new TaskStopService(NullLogger<TaskStopService>.Instance), accountSwitcher: switcher, accountService: accounts)
        {
            GameLeaseFactory = _ => Task.FromResult(new PuloniaGameTaskLease(null!, () => { }))
        };

    /// <summary>提交并等待一次运行结束。</summary>
    /// <param name="service">任务服务</param>
    /// <param name="request">运行请求</param>
    private static async Task<PuloniaTaskRunView> RunAsync(PuloniaTaskService service, PuloniaTaskRequest request)
    {
        var id = await service.EnqueueAsync(request);
        return await service.WaitForCompletionAsync(id).WaitAsync(WaitLimit);
    }

    /// <summary>轮询直到条件成立；超过上限时失败。</summary>
    /// <param name="condition">等待的条件</param>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + WaitLimit;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("等待条件成立超时。");
            await Task.Delay(50);
        }
    }

    /// <summary>假的切号器：读不到 UID，目录中只有一个账号时两个实例都为它运行。</summary>
    private sealed class FakeSwitcher : IPuloniaGenshinAccountSwitcher
    {
        /// <inheritdoc />
        public Task<string> PrepareAsync(GameRuntime runtime, PuloniaGenshinAccountProfile account, CancellationToken ct)
            => Task.FromResult(account.Uid!);

        /// <inheritdoc />
        public Task VerifyAsync(GameRuntime runtime, string expectedUid, CancellationToken ct) => Task.CompletedTask;

        /// <inheritdoc />
        public Task<string?> TryReadUidAsync(GameRuntime runtime, IReadOnlyCollection<string> knownUids, CancellationToken ct)
            => Task.FromResult<string?>(null);

        /// <inheritdoc />
        public Task<(string Uid, string ImagePath)> CaptureCurrentAccountAsync(GameRuntime runtime, string accountId, CancellationToken ct)
            => throw new InvalidOperationException("测试不采集图片。");
    }

    /// <summary>需要游戏会话的假执行器；可在执行中等待测试放行，用来让两个运行重叠。</summary>
    private sealed class GameExecutor : IPuloniaTaskExecutor
    {
        /// <summary>任务类型。</summary>
        public const string TaskType = "test.game";

        /// <summary>执行次数，跨线程累加。</summary>
        private int _executions;

        /// <summary>执行时是否等待 <see cref="Release"/>。</summary>
        public bool Block { get; init; }

        /// <summary>第一次进入执行时完成。</summary>
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>测试放行被阻塞的执行。</summary>
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>执行次数。</summary>
        public int Executions => Volatile.Read(ref _executions);

        /// <inheritdoc />
        public IReadOnlyList<PuloniaTaskDefinition> Definitions { get; } = [new()
        {
            TaskType = TaskType, RequiresGameSession = true,
            ParameterSchema = new JObject { ["type"] = "object", ["additionalProperties"] = true }
        }];

        /// <inheritdoc />
        public async Task<PuloniaTaskOutcome> ExecuteAsync(PuloniaTaskPreparedTask task, PuloniaTaskExecutionContext context,
            CancellationToken ct)
        {
            Interlocked.Increment(ref _executions);
            Entered.TrySetResult();
            if (Block)
                await Release.Task.WaitAsync(ct);
            return PuloniaTaskOutcome.Success("完成");
        }
    }
}
