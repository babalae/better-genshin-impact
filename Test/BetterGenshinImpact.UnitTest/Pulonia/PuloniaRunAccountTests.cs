using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>
/// 运行开始时确定运行账号：有多个账号时以选中的账号为准，核验或切换；只有一个账号时按游戏里的 UID 认出（没见过的自动登记）。
/// 用假的切号器和不触碰游戏的租约，只验证任务服务的账号流程。
/// </summary>
public sealed class PuloniaRunAccountTests : IDisposable
{
    /// <summary>本测试独占的目录。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>有多个账号：为当前账号执行，游戏里不是它就切换；节点执行前再核验一次。</summary>
    [Fact] public async Task RunsForCurrentAccount()
    {
        using var context = await TestContext.CreateAsync(_directory, myUid: "100000001");
        var alt = await context.AddAccountAsync("小号", "100000002");
        context.Switcher.GameUid = context.MyAccount.Uid;
        context.Accounts.SelectAccount(alt.Id);
        var plan = await context.SavePlanAsync();
        var run = await context.RunAsync(plan);
        Assert.Equal(PuloniaTaskRunStatus.Succeeded, run.Status);
        Assert.Equal((alt.Id, alt.Uid), (run.AccountId, run.VerifiedUid));
        Assert.Equal(1, context.Switcher.VerifyCalls);
        // 执行器拿到的运行账号与运行记录一致（首领领奖次数按它计）
        Assert.Equal(alt.Id, Assert.Single(context.Executor.AccountIds));
        Assert.Equal(2, (await context.Accounts.LoadAccountsAsync()).Accounts.Count);
    }

    /// <summary>当前账号还没有 UID：读到新的 UID 记给它；读不到或登录着另一个已知账号时停下，不记错账号。</summary>
    [Fact] public async Task CurrentAccountWithoutUidIsIdentified()
    {
        using var context = await TestContext.CreateAsync(_directory);
        var alt = await context.AddAccountAsync("小号", "100000002");
        context.Accounts.SelectAccount(context.MyAccount.Id);
        var plan = await context.SavePlanAsync();
        var unreadable = await context.RunAsync(plan);
        Assert.Equal((PuloniaTaskRunStatus.NeedsAttention, null), (unreadable.Status, unreadable.AccountId));
        context.Switcher.GameUid = alt.Uid;
        var other = await context.RunAsync(plan);
        Assert.Equal((PuloniaTaskRunStatus.NeedsAttention, null), (other.Status, other.AccountId));
        Assert.Contains("“小号”", other.Message);
        Assert.Equal(0, context.Executor.Executions);

        context.Switcher.GameUid = "100000001";
        Assert.Equal(context.MyAccount.Id, (await context.RunAsync(plan)).AccountId);
        Assert.Equal("100000001", (await context.Accounts.LoadAccountsAsync()).Accounts[0].Uid);
    }

    /// <summary>首次运行：读到的 UID 填给还没有 UID 的“我的账号”，服务器按 UID 首位推断。</summary>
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

    /// <summary>只有一个账号时读到新的 UID：新建“账号 尾号 1234”、为它执行并切换过去；尾号重名时用完整 UID 命名。</summary>
    [Fact] public async Task UnknownUidAddsAccount()
    {
        using var context = await TestContext.CreateAsync(_directory, myUid: "100000001");
        context.Accounts.SelectAccount(context.MyAccount.Id);
        context.Switcher.GameUid = "600001234";
        var run = await context.RunAsync(await context.SavePlanAsync());
        await context.Accounts.GetOrAddAccountByUidAsync("800001234");
        var accounts = (await context.Accounts.LoadAccountsAsync()).Accounts;
        Assert.Equal(["我的账号", "账号 尾号 1234", "账号 800001234"], accounts.Select(account => account.Name));
        Assert.Equal([accounts[1].Id, accounts[1].Id], new[] { run.AccountId, context.Accounts.CurrentAccountId });
        Assert.Equal([PuloniaTaskServerTimeZone.America, PuloniaTaskServerTimeZone.UtcPlus8],
            accounts.Skip(1).Select(account => account.ServerTimeZone));
    }

    /// <summary>只有一个账号时读不到 UID 也照常执行，之后也不核验。</summary>
    [Fact] public async Task UnreadableUidRunsWithSingleAccount()
    {
        using var context = await TestContext.CreateAsync(_directory, myUid: "100000001");
        var plan = await context.SavePlanAsync();
        var single = await context.RunAsync(plan);
        Assert.Equal(PuloniaTaskRunStatus.Succeeded, single.Status);
        Assert.Equal((context.MyAccount.Id, (string?)null), (single.AccountId, single.VerifiedUid));
        Assert.Equal(0, context.Switcher.VerifyCalls);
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

    /// <summary>指明账号：不论当前是哪个账号，游戏里不是它时切换，运行记录写入核验 UID。</summary>
    [Fact] public async Task SpecifiedAccountSwitches()
    {
        using var context = await TestContext.CreateAsync(_directory);
        var target = await context.AddAccountAsync("小号", "100000002");
        context.Switcher.GameUid = "100000009";
        var run = await context.RunAsync(await context.SavePlanAsync(), target.Id);
        Assert.Equal(PuloniaTaskRunStatus.Succeeded, run.Status);
        Assert.Equal((target.Id, "100000002"), (run.AccountId, run.VerifiedUid));
        Assert.Contains(run.NodeResults, result => result.TaskType == "genshin.account.prepare");
        Assert.Equal(1, context.Switcher.VerifyCalls);
        // 切换前游戏里的 UID 不会被登记为新账号
        Assert.Equal(2, (await context.Accounts.LoadAccountsAsync()).Accounts.Count);
    }

    /// <summary>指明账号：不能切换或切换失败时停下并说明，不执行任何节点，账号占用已释放。</summary>
    [Fact] public async Task SpecifiedAccountSwitchFailureNeedsAttention()
    {
        using var context = await TestContext.CreateAsync(_directory);
        var target = await context.AddAccountAsync("小号", "100000002");
        context.Switcher.GameUid = "100000009";
        context.Switcher.SwitchFailure = "登录需要验证码，请人工处理后重新运行。";
        var run = await context.RunAsync(await context.SavePlanAsync(), target.Id);
        Assert.Equal(PuloniaTaskRunStatus.NeedsAttention, run.Status);
        Assert.Contains("验证码", run.Message);
        Assert.Equal(0, context.Executor.Executions);
        Assert.Null(context.Accounts.GetAccountOccupant(target.Id));
    }

    /// <summary>用户正在操作时，不能自动换号就等他在游戏里登录：登录别的账号时继续等，登录要运行的账号后自动继续。</summary>
    [Theory]
    [InlineData("100000002")]
    [InlineData(null)]
    public async Task AttendedRunWaitsForLogin(string? targetUid)
    {
        using var context = await TestContext.CreateAsync(_directory, myUid: targetUid is null ? null : "100000001");
        var target = targetUid is null ? context.MyAccount : await context.AddAccountAsync("小号", targetUid);
        var other = await context.AddAccountAsync("三号", "100000003");
        context.Switcher.GameUid = other.Uid;
        context.Switcher.SwitchFailure = "没有填写登录资料。";
        var id = await context.Service.EnqueueAsync(new PuloniaTaskRequest { PlanId = (await context.SavePlanAsync()).Id },
            new PuloniaRunContext { AccountId = target.Id, IsAttended = true });

        await context.WaitAsync(id, run => run.IsWaitingForLogin);
        Assert.Contains($"“{target.Name}”", (await context.Service.GetRunAsync(id)).Message);
        await Task.Delay(1500);
        Assert.Equal(PuloniaTaskRunStatus.Running, (await context.Service.GetRunAsync(id)).Status);

        context.Switcher.GameUid = "100000002";
        var run = await context.Service.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal((PuloniaTaskRunStatus.Succeeded, target.Id, "100000002"), (run.Status, run.AccountId, run.VerifiedUid));
        Assert.False(run.IsWaitingForLogin);
    }

    /// <summary>撤销自动添加的账号后，同一个 UID 不再新建，算作原来的账号；填给没有 UID 的账号不算新建。</summary>
    [Fact] public async Task DismissedAccountIsNotAddedAgain()
    {
        using var context = await TestContext.CreateAsync(_directory);
        var discovered = new List<string>();
        context.Accounts.AccountDiscovered += (_, account) => discovered.Add(account.Uid!);
        await context.Accounts.GetOrAddAccountByUidAsync("100000001");
        var added = await context.Accounts.GetOrAddAccountByUidAsync("100000002");
        Assert.Equal(["100000002"], discovered);

        await context.Accounts.DismissDiscoveredAccountAsync(added!.Id);
        Assert.Null(await context.Accounts.GetOrAddAccountByUidAsync("100000002"));
        context.Switcher.GameUid = "100000002";
        Assert.Equal(context.MyAccount.Id, (await context.RunAsync(await context.SavePlanAsync())).AccountId);
        Assert.Single((await context.Accounts.LoadAccountsAsync()).Accounts);
    }

    /// <summary>仅清理本测试创建的独占目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    /// <summary>一组测试共用的存储、账号服务、假切号器、游戏执行器与任务服务。</summary>
    private sealed class TestContext : IDisposable
    {
        /// <summary>临时目录中的 Pulonia 存储。</summary>
        public PuloniaTaskStore Store { get; }
        /// <summary>主实例的账号服务。</summary>
        public PuloniaAccountService Accounts { get; }
        /// <summary>假的切号器。</summary>
        public FakeSwitcher Switcher { get; } = new();
        /// <summary>需要游戏会话的假执行器。</summary>
        public GameExecutor Executor { get; } = new();
        /// <summary>任务服务。</summary>
        public PuloniaTaskService Service { get; }
        /// <summary>账号目录初始自带的“我的账号”。</summary>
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

        /// <summary>建立环境并可选地给“我的账号”填写 UID。</summary>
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

        /// <summary>新增一个带 UID 的账号。</summary>
        public async Task<PuloniaGenshinAccountProfile> AddAccountAsync(string name, string uid)
        {
            var settings = await Accounts.LoadAccountsAsync();
            var account = new PuloniaGenshinAccountProfile { Name = name, Uid = uid, ListText = "123****45" };
            settings.Accounts.Add(account);
            await Accounts.SaveAccountsAsync(settings, new Dictionary<string, (string, string)>());
            return account;
        }

        /// <summary>保存一份只含游戏节点的计划，默认一个节点。</summary>
        public Task<PuloniaTaskPlan> SavePlanAsync(int nodes = 1) => Store.SavePlanAsync(new PuloniaTaskPlan
        {
            Name = "账号测试",
            RootTask = new PuloniaTask { Children = Enumerable.Range(1, nodes)
                .Select(index => new PuloniaTask { Name = "游戏任务 " + index, TaskType = GameExecutor.TaskType }).ToList() }
        });

        /// <summary>提交并等待一次运行结束。</summary>
        public async Task<PuloniaTaskRunView> RunAsync(PuloniaTaskPlan plan, string? accountId = null)
        {
            var id = await Service.EnqueueAsync(new PuloniaTaskRequest { PlanId = plan.Id }, new PuloniaRunContext { AccountId = accountId });
            return await Service.WaitForCompletionAsync(id).WaitAsync(TimeSpan.FromSeconds(20));
        }

        /// <summary>等到运行进入某个状态。</summary>
        public async Task WaitAsync(string runId, Func<PuloniaTaskRunView, bool> condition)
        {
            for (var i = 0; i < 1000 && !condition(await Service.GetRunAsync(runId)); i++)
                await Task.Delay(10);
            Assert.True(condition(await Service.GetRunAsync(runId)));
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

    /// <summary>需要游戏会话的假执行器，记录收到的运行账号。</summary>
    private sealed class GameExecutor : IPuloniaTaskExecutor
    {
        /// <summary>任务类型。</summary>
        public const string TaskType = "test.game";
        /// <summary>执行次数。</summary>
        public int Executions { get; private set; }
        /// <summary>每次执行时的附加动作，例如模拟执行中换了账号。</summary>
        public Action? OnExecute { get; set; }
        /// <summary>每次执行收到的运行账号 ID。</summary>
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
