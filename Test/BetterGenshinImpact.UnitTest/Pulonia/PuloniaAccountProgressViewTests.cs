using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.View.Controls;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using BetterGenshinImpact.ViewModel.Windows.Pulonia;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>
/// 按账户查看路线 CD 与首领领奖的界面逻辑（统筹设计 5.6、9.3）：路线 CD 记录按现在的规则显示，
/// 以及账户窗口的“查看路线 CD”请求与“首领领奖”列表。
/// 只构造视图模型（账户窗口的内容另在 STA 线程实际实例化并布局），不启动主程序、不显示窗口、不触碰游戏。
/// </summary>
public sealed class PuloniaAccountProgressViewTests : IDisposable
{
    /// <summary>本测试独占的目录，不接触用户真实账户与计划。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>路线 CD 总览：记录时未识别规则的路线，规则表补上后按现在的规则显示为 CD 中；手动设为不检查的仍按记录显示。</summary>
    [Fact]
    public void RouteCooldownEntry_ReidentifiesUnmatchedRecord()
    {
        PuloniaRouteCooldownState GetState(PuloniaRouteRefreshRuleSource source) => new PuloniaRouteCooldownEntryViewModel(
            new PuloniaRouteCompletion
            {
                Route = "repository:official/pathing/地方特产/至冬/妖精绿艾/01-妖精绿艾.json", CompletedAt = DateTimeOffset.UtcNow,
                Rule = new PuloniaRouteCompletionRule { Mode = PuloniaRouteRefreshMode.Disabled, Source = source }
            }, "acc_x", 480, DateTimeOffset.UtcNow).State;
        Assert.Equal(PuloniaRouteCooldownState.CoolingDown, GetState(PuloniaRouteRefreshRuleSource.Unmatched));
        Assert.Equal(PuloniaRouteCooldownState.NotChecked, GetState(PuloniaRouteRefreshRuleSource.Manual));
    }

    /// <summary>
    /// 账户窗口：“查看路线 CD”请求在窗口打开后选中账户、切到“路线 CD”并按计划筛选；“首领领奖”按所选账户列出各计划（含一条龙配置）
    /// 首领讨伐节点当前批次的次数，没有记录时说明；两个新页签都能实际实例化并布局。
    /// </summary>
    [Fact]
    public Task AccountsWindow_AppliesRouteCooldownRequestAndListsBossRewards() => RunSta(async () =>
    {
        using var store = new PuloniaTaskStore(_directory);
        var accounts = new PuloniaAccountService(store, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary));
        var (my, alt) = await AddAltAccountAsync(accounts);
        // 测试数据：普通计划“日常”（分组“周常”下的首领讨伐，批次 batch、上限 10）与乙的一条龙配置各有一个首领讨伐节点
        var boss = new PuloniaTask
        {
            Name = "讨伐", TaskType = BossTaskType,
            Parameters = new JObject
            {
                [PuloniaSoloTaskExecutor.BossRewardCountResetParameter] = "batch",
                [PuloniaSoloTaskExecutor.BossTotalRunCountLimitParameter] = 10
            }
        };
        var plan = await store.SavePlanAsync(new PuloniaTaskPlan
        {
            Name = "日常",
            RootTask = new PuloniaTask { Name = "根", Children = [new PuloniaTask { Name = "周常", TaskType = "group", Children = [boss] }] }
        });
        var dragonBoss = new PuloniaTask { Name = "首领", TaskType = BossTaskType };
        var dragon = await store.SavePlanAsync(new PuloniaTaskPlan
        {
            Name = "乙的一条龙", Purpose = PuloniaTaskPlanPurpose.OneDragon, AccountId = alt.Id,
            RootTask = new PuloniaTask { Name = "根", Children = [dragonBoss] }
        });
        // 乙在“日常”当前批次领奖 2 次（旧批次 1 次不计入），在一条龙中领奖 1 次；我的账户没有记录
        await accounts.IncrementBossRewardCountAsync(alt.Id, plan.Id, boss.Id, "batch");
        await accounts.IncrementBossRewardCountAsync(alt.Id, plan.Id, boss.Id, "batch");
        await accounts.IncrementBossRewardCountAsync(alt.Id, plan.Id, boss.Id, "old");
        await accounts.IncrementBossRewardCountAsync(alt.Id, dragon.Id, dragonBoss.Id, "");
        await using var service = CreateService(store, accounts);
        var vm = new PuloniaAccountsViewModel(accounts, store, new PuloniaGameTaskCoordinator(null!), new NoGameSwitcher(),
            CreateSession(store, service, accounts));

        // 1. 先记下请求再打开窗口：账户列表就绪后选中乙、切到“路线 CD”，计划选项建立后按一条龙配置筛选
        vm.RequestShowRouteCooldowns(alt.Id, dragon.Id);
        await vm.OpenAsync();
        Assert.Equal(alt.Id, vm.SelectedAccount?.Id);
        Assert.Equal(PuloniaAccountsViewModel.RouteCooldownTabIndex, vm.SelectedDetailTabIndex);
        await vm.RouteCooldowns.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(dragon.Id, vm.RouteCooldowns.SelectedPlan?.Key);

        // 2. 首领领奖：乙在两个计划中的当前批次次数
        await vm.BossRewards.LoadAsync();
        Assert.Equal([("日常", "周常 / 讨伐", "2 次（上限 10）"), ("一条龙：乙的一条龙", "首领", "1 次")],
            vm.BossRewards.Entries.Select(entry => (entry.PlanName, entry.NodeName, entry.CountText)));

        // 3. 切换到没有记录的账户：列表为空并说明
        vm.SelectedAccount = vm.Accounts.First(item => item.Id == my.Id);
        await vm.BossRewards.LoadAsync();
        Assert.Empty(vm.BossRewards.Entries);
        Assert.Equal("这个账户还没有领奖记录。", vm.BossRewards.EmptyText);
        Assert.False(vm.HasUnsavedChanges);

        // 4. 两个新页签都能实际实例化并布局
        var page = new PuloniaAccountsView { DataContext = vm };
        vm.SelectedDetailTabIndex = PuloniaAccountsViewModel.RouteCooldownTabIndex;
        Layout(page, 1100, 720);
        Assert.Contains(VisualChildren(page).OfType<ListBox>(), list => list.Name == "CooldownList");
        vm.SelectedDetailTabIndex = PuloniaAccountsViewModel.BossRewardTabIndex;
        Layout(page, 1100, 720);
        Assert.Contains(VisualChildren(page).OfType<TextBlock>(),
            text => text.Text == vm.BossRewards.EmptyText && text.Visibility == Visibility.Visible);
        vm.Close();
    });

    /// <summary>仅清理本测试创建的独占目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    /// <summary>自动首领讨伐节点的任务类型。</summary>
    private static string BossTaskType => PuloniaSoloTaskExecutor.ToTaskType(AutoBossTask.TaskId);

    /// <summary>在“我的账户”之外新增有 UID 的账户“乙”，返回两个已保存的账户。</summary>
    private static async Task<(PuloniaGenshinAccountProfile My, PuloniaGenshinAccountProfile Alt)> AddAltAccountAsync(
        IPuloniaAccountService accounts)
    {
        var settings = await accounts.LoadAccountsAsync();
        settings.Accounts.Add(new PuloniaGenshinAccountProfile { Name = "乙", Uid = "100000002" });
        settings = (await accounts.SaveAccountsAsync(settings, new Dictionary<string, (string, string)>())).Settings;
        return (settings.Accounts[0], settings.Accounts[1]);
    }

    /// <summary>建立没有执行器、不触碰游戏的任务服务（队列为空，不会执行任何运行）；只用于构造编辑会话。</summary>
    private static PuloniaTaskService CreateService(PuloniaTaskStore store, IPuloniaAccountService accounts)
        => new(store, new PuloniaTaskBuilder(store), [], new PuloniaGameTaskCoordinator(null!),
            new TaskStopService(NullLogger<TaskStopService>.Instance), accountService: accounts);

    /// <summary>建立与页面共用账户服务的编辑会话。</summary>
    private static PuloniaPlanEditingSession CreateSession(PuloniaTaskStore store, IPuloniaTaskService service,
        IPuloniaAccountService accounts)
        => new(store, new PuloniaTaskClipboardService(), service, new PuloniaTaskResourceCatalog(), accounts);

    /// <summary>按给定尺寸测量与排列，并完成一次布局。</summary>
    private static void Layout(FrameworkElement element, double width, double height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }

    /// <summary>遍历实际模板生成的控件，验证模板内部绑定而非仅验证外层尺寸。</summary>
    private static IEnumerable<DependencyObject> VisualChildren(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in VisualChildren(child)) yield return descendant;
        }
    }

    /// <summary>给异步 ViewModel 提供 WPF 调度上下文，完成后结束线程。</summary>
    private static Task RunSta(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); completion.SetResult(); }
                catch (Exception ex) { completion.SetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    /// <summary>页面测试不执行游戏操作；任何调用都使测试失败。</summary>
    private sealed class NoGameSwitcher : IPuloniaGenshinAccountSwitcher
    {
        /// <inheritdoc />
        public Task<string> PrepareAsync(GameRuntime runtime, PuloniaGenshinAccountProfile account, CancellationToken ct)
            => throw new InvalidOperationException("页面测试不应切换账户。");

        /// <inheritdoc />
        public Task VerifyAsync(GameRuntime runtime, string expectedUid, CancellationToken ct)
            => throw new InvalidOperationException("页面测试不应核验 UID。");

        /// <inheritdoc />
        public Task<string?> TryReadUidAsync(GameRuntime runtime, IReadOnlyCollection<string> knownUids, CancellationToken ct)
            => throw new InvalidOperationException("页面测试不应读取 UID。");

        /// <inheritdoc />
        public Task<(string Uid, string ImagePath)> CaptureCurrentAccountAsync(GameRuntime runtime, string accountId, CancellationToken ct)
            => throw new InvalidOperationException("页面测试不应采集图片。");
    }
}
