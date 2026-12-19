using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.Service.AccountRecords;
using BetterGenshinImpact.View.Controls;
using BetterGenshinImpact.ViewModel.Controls;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using BetterGenshinImpact.ViewModel.Windows.Pulonia;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>
/// 账户窗口：用临时目录中的账户数据构造视图模型与窗口内容，在 STA 线程实际实例化 XAML 并布局，
/// 不启动主程序、不显示窗口、不触碰游戏。另验证删除账户时清理账户图片与运行账户入口的规则。
/// </summary>
public sealed class PuloniaAccountsWindowTests : IDisposable
{
    /// <summary>本测试独占的目录，不接触用户真实账户与凭据。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>有多个账户时显示列表，各行带 UID 尾号、正在哪个实例做什么与最近一次运行，布局不抛出异常。</summary>
    [Fact] public Task ViewInstantiatesAndLaysOutWithMultipleAccounts() => RunSta(async () =>
    {
        using var store = new PuloniaTaskStore(_directory);
        var accounts = new PuloniaAccountService(store, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary));
        // 测试数据：“我的账户”加两个有 UID 的账户；云原神实例“小号a”正在为“乙”运行，“丙”有一次已结束的运行
        var settings = await accounts.LoadAccountsAsync();
        settings.Accounts.Add(new PuloniaGenshinAccountProfile { Name = "乙", Uid = "100000002", ListText = "138****0000" });
        settings.Accounts.Add(new PuloniaGenshinAccountProfile { Name = "丙", Uid = "100000003", ServerTimeZone = PuloniaTaskServerTimeZone.Europe });
        settings = (await accounts.SaveAccountsAsync(settings, new Dictionary<string, (string, string)>())).Settings;
        const string child = "webview:小号a";
        var active = Run(child, settings.Accounts[1].Id, PuloniaTaskRunStatus.Running);
        await store.SaveStateAsync(child, new PuloniaTaskState { ActiveRun = active });
        using var occupancy = store.TryAcquireAccountOccupancy(settings.Accounts[1].Id,
            new PuloniaLockOwner { InstanceKey = child, RunId = active.RunId }, out _);
        await store.ArchiveRunAsync(Run(child, settings.Accounts[2].Id, PuloniaTaskRunStatus.Succeeded));

        await using var service = CreateService(store, accounts);
        var vm = CreateViewModel(store, accounts, service);
        await vm.LoadAsync(force: false);
        Assert.Equal(3, vm.Accounts.Count);
        Assert.True(vm.ShowAccountList);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal(("", "还没有运行记录。"), (vm.Accounts[0].RunningText, vm.Accounts[0].LastRunText));
        Assert.Equal("正在云原神 · 小号a 做 每日一条龙", vm.Accounts[1].RunningText);
        Assert.False(vm.Accounts[2].IsRunning);
        Assert.EndsWith(" · 每日一条龙", vm.Accounts[2].LastRunSummary);
        Assert.Contains("已完成", vm.Accounts[2].LastRunText);
        Assert.Equal("UID 尾号 0002", vm.Accounts[1].UidText);
        // 选中的“我的账户”没有 UID，不能测试切换
        Assert.False(vm.TestSwitchCommand.CanExecute(null));

        var view = new PuloniaAccountsView { DataContext = vm };
        Layout(view, 1100, 720);
        Assert.True(view.ActualWidth > 0);
        var list = Assert.Single(VisualChildren(view).OfType<ListBox>().Where(box => ReferenceEquals(box.ItemsSource, vm.Accounts)));
        Assert.Equal(Visibility.Visible, ((FrameworkElement)list.Parent).Visibility);
        Assert.Equal(3, list.Items.Count);
        Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(0));
        // 列表中显示正在做什么
        Assert.Contains(VisualChildren(list).OfType<TextBlock>(), text => text.Text == "正在云原神 · 小号a 做 每日一条龙");

        // 选中其他账户、切换到“自动切换”页签后重新布局，草稿修改标记为未保存
        vm.SelectedAccount = vm.Accounts[2];
        vm.SelectedDetailTabIndex = 1;
        Layout(view, 1100, 720);
        // 按登录方式只显示会用到的输入项：改为“列表文字”后不再显示账号和密码
        Assert.Contains(VisualChildren(view).OfType<PasswordBox>(), box => IsShown(box, view));
        vm.Accounts[2].LoginMode = PuloniaGenshinAccountLoginMode.ListText;
        Layout(view, 1100, 720);
        Assert.DoesNotContain(VisualChildren(view).OfType<PasswordBox>(), box => IsShown(box, view));
        vm.Accounts[2].ListText = "139****1111";
        Assert.True(vm.HasUnsavedChanges);
        Assert.True(vm.SaveCommand.CanExecute(null));
        Assert.True(vm.TestSwitchCommand.CanExecute(null));
        // 调整顺序后保存，目录按新顺序写入，修改清除
        vm.MoveUpCommand.Execute(null);
        Assert.Equal("丙", vm.Accounts[1].Name);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedChanges);
        var saved = await accounts.LoadAccountsAsync();
        Assert.Equal(["我的账户", "丙", "乙"], saved.Accounts.Select(account => account.Name));
        Assert.Equal("139****1111", saved.Accounts[1].ListText);

        // “库存”页签：实际实例化并布局，读取所选账户的库存；切换账户后随之改变
        await new InventoryStore(new InventoryCatalog(), store).SetLocalQuantityAsync(vm.Accounts[1].Id, "摩拉", 12);
        vm.SelectedDetailTabIndex = PuloniaAccountsViewModel.InventoryTabIndex;
        Layout(view, 1100, 720);
        var inventory = Assert.Single(VisualChildren(view).OfType<AccountRecordsInventoryView>());
        Assert.Same(vm.Inventory, inventory.DataContext);
        await vm.Inventory!.ShowCommand.ExecuteAsync(null);
        Assert.Equal(vm.Accounts[1].Id, vm.Inventory.AccountId);
        Assert.Equal(12, Assert.Single(vm.Inventory.Rows).Quantity);
        vm.SelectedAccount = vm.Accounts[0];
        Assert.Equal(vm.Accounts[0].Id, vm.Inventory.AccountId);
        Assert.Empty(vm.Inventory.Rows);
        vm.Inventory.HideCommand.Execute(null);
    });

    /// <summary>只有一个账户时列表收起、直接显示该账户的资料，顶部说明不需要提前设置。</summary>
    [Fact] public Task ViewCollapsesListWithSingleAccount() => RunSta(async () =>
    {
        using var store = new PuloniaTaskStore(_directory);
        var accounts = new PuloniaAccountService(store, new PuloniaInstanceKeyProvider("webview:小号a"));
        await using var service = CreateService(store, accounts);
        var vm = CreateViewModel(store, accounts, service);
        await vm.LoadAsync(force: false);
        Assert.True(vm.IsSingleAccount);
        Assert.Same(vm.Accounts[0], vm.SelectedAccount);
        Assert.False(vm.DeleteAccountCommand.CanExecute(null));
        // 云原神实例不能测试切换
        Assert.True(vm.IsCloudInstance);
        Assert.Equal("云原神实例不能切换账户。", vm.TestSwitchHint);

        var view = new PuloniaAccountsView { DataContext = vm };
        Layout(view, 900, 640);
        var list = Assert.Single(VisualChildren(view).OfType<ListBox>().Where(box => ReferenceEquals(box.ItemsSource, vm.Accounts)));
        Assert.Equal(Visibility.Collapsed, ((FrameworkElement)list.Parent).Visibility);
        Assert.Contains(VisualChildren(view).OfType<TextBlock>(), text => text.Text.StartsWith("不需要提前设置") && IsShown(text, view));
        // 资料中的名称输入框绑定到唯一账户
        Assert.Contains(VisualChildren(view).OfType<TextBox>(), box => box.Text == PuloniaGenshinAccountProfile.MyAccountName);
    });

    /// <summary>删除账户后，它不再被引用的账户图片（含被替换的旧图片）一并删除，其他账户的图片保留。</summary>
    [Fact] public async Task RemovingAccountDeletesItsUnreferencedImages()
    {
        using var store = new PuloniaTaskStore(_directory);
        var accounts = new PuloniaAccountService(store, new PuloniaInstanceKeyProvider(PuloniaInstanceKey.Primary));
        var settings = await accounts.LoadAccountsAsync();
        var target = new PuloniaGenshinAccountProfile { Name = "乙", Uid = "100000002" };
        var other = new PuloniaGenshinAccountProfile { Name = "丙", Uid = "100000003" };
        var oldImage = await store.CreateAccountImageAsync(target.Id, [1, 2, 3]);
        target.ImagePath = await store.CreateAccountImageAsync(target.Id, [4, 5, 6]);
        other.ImagePath = await store.CreateAccountImageAsync(other.Id, [7, 8, 9]);
        settings.Accounts.Add(target);
        settings.Accounts.Add(other);
        settings = (await accounts.SaveAccountsAsync(settings, new Dictionary<string, (string, string)>())).Settings;
        Assert.Null(await accounts.CheckAccountRemovalAsync(target.Id));

        settings.Accounts.RemoveAll(account => account.Id == target.Id);
        await accounts.SaveAccountsAsync(settings, new Dictionary<string, (string, string)>());
        Assert.False(File.Exists(store.GetAccountImagePath(oldImage)));
        Assert.False(File.Exists(store.GetAccountImagePath(target.ImagePath!)));
        Assert.True(File.Exists(store.GetAccountImagePath(other.ImagePath!)));
    }

    /// <summary>运行账户入口：只有一个账户且没有指定账户时不显示；只能指定有 UID 的账户；指定的账户不可用时提示。</summary>
    [Fact] public void RunAccountRulesMatchBothPages()
    {
        var my = PuloniaGenshinAccountProfile.CreateMyAccount(PuloniaTaskServerTimeZone.UtcPlus8);
        var alt = new PuloniaGenshinAccountProfile { Name = "乙", Uid = "100000002" };
        Assert.False(PuloniaRunAccountText.ShouldShow(null, 1));
        Assert.True(PuloniaRunAccountText.ShouldShow(null, 2));
        Assert.True(PuloniaRunAccountText.ShouldShow(alt.Id, 1));
        var options = PuloniaRunAccountText.BuildOptions([my, alt]);
        Assert.Equal([PuloniaRunAccountText.GameAccountKey, alt.Id], options.Select(option => option.Key));
        Assert.False(PuloniaRunAccountText.CanSpecify(my.Id, [my, alt]));
        Assert.True(PuloniaRunAccountText.CanSpecify(alt.Id, [my, alt]));
        Assert.Equal("运行账户：游戏里登录的账户", PuloniaRunAccountText.Describe(null, [my, alt]));
        Assert.Equal("运行账户：乙", PuloniaRunAccountText.Describe(alt.Id, [my, alt]));
        Assert.Null(PuloniaRunAccountText.GetProblem(alt.Id, [my, alt]));
        Assert.Contains("已删除", PuloniaRunAccountText.GetProblem("acc_missing", [my]));
        Assert.Contains("没有 UID", PuloniaRunAccountText.GetProblem(my.Id, [my]));
    }

    /// <summary>仅清理本测试创建的独占目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    /// <summary>建立没有执行器、不触碰游戏的任务服务（队列为空，不会执行任何运行）；账户窗口只用它构造编辑会话。</summary>
    private static PuloniaTaskService CreateService(PuloniaTaskStore store, IPuloniaAccountService accounts)
        => new(store, new PuloniaTaskBuilder(store), [], new PuloniaGameTaskCoordinator(null!),
            new TaskStopService(NullLogger<TaskStopService>.Instance), accountService: accounts);

    /// <summary>建立账户窗口的视图模型：编辑会话与窗口共用同一账户服务，游戏操作替换为会使测试失败的空实现。</summary>
    private static PuloniaAccountsViewModel CreateViewModel(PuloniaTaskStore store, IPuloniaAccountService accounts,
        IPuloniaTaskService service)
        => new(accounts, store, new PuloniaGameTaskCoordinator(null!), new NoGameSwitcher(),
            new PuloniaPlanEditingSession(store, new PuloniaTaskClipboardService(), service, new PuloniaTaskResourceCatalog(), accounts),
            CreateInventory(store), runOverview: new PuloniaRunOverview(service, store, accounts.CurrentInstanceKey));

    /// <summary>建立与账户共用数据根的库存页签视图模型。</summary>
    private static AccountRecordsInventoryViewModel CreateInventory(PuloniaTaskStore store)
    {
        var catalog = new InventoryCatalog();
        return new AccountRecordsInventoryViewModel(new InventoryStore(catalog, store), catalog, new InventoryIconCache());
    }

    /// <summary>建立一条为指定账户执行的运行记录，计划名为“每日一条龙”。</summary>
    /// <param name="instanceKey">执行实例键</param>
    /// <param name="accountId">运行账户 ID</param>
    /// <param name="status">运行状态</param>
    private static PuloniaTaskRunRecord Run(string instanceKey, string accountId, PuloniaTaskRunStatus status)
    {
        var now = DateTimeOffset.UtcNow;
        var isFinal = status is not (PuloniaTaskRunStatus.Queued or PuloniaTaskRunStatus.Running);
        return new PuloniaTaskRunRecord
        {
            RunId = PuloniaId.NewRunId(now) + BetterGenshinImpact.Helpers.ShortId.Create(null, 4), PlanName = "每日一条龙",
            Request = new PuloniaTaskRequest { PlanId = "plan-test" }, SnapshotJson = "{}", Instance = instanceKey, AccountId = accountId,
            Status = status, Message = "测试运行", SubmittedAt = now, StartedAt = now, FinishedAt = isFinal ? now : null
        };
    }

    /// <summary>按给定尺寸测量与排列，并完成一次布局。</summary>
    private static void Layout(FrameworkElement element, double width, double height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }

    /// <summary>元素及其上级（到视图为止）是否都没有被隐藏；未显示窗口时 IsVisible 始终为 false，不能直接使用。</summary>
    private static bool IsShown(DependencyObject element, DependencyObject root)
    {
        for (var current = element; current is not null && !ReferenceEquals(current, root); current = VisualTreeHelper.GetParent(current))
            if (current is UIElement { Visibility: not Visibility.Visible })
                return false;
        return true;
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

    /// <summary>窗口测试不执行游戏操作；任何调用都使测试失败。</summary>
    private sealed class NoGameSwitcher : IPuloniaGenshinAccountSwitcher
    {
        /// <inheritdoc />
        public Task<string> PrepareAsync(GameRuntime runtime, PuloniaGenshinAccountProfile account, CancellationToken ct)
            => throw new InvalidOperationException("窗口测试不应切换账户。");

        /// <inheritdoc />
        public Task VerifyAsync(GameRuntime runtime, string expectedUid, CancellationToken ct)
            => throw new InvalidOperationException("窗口测试不应核验 UID。");

        /// <inheritdoc />
        public Task<string?> TryReadUidAsync(GameRuntime runtime, IReadOnlyCollection<string> knownUids, CancellationToken ct)
            => throw new InvalidOperationException("窗口测试不应读取 UID。");

        /// <inheritdoc />
        public Task<(string Uid, string ImagePath)> CaptureCurrentAccountAsync(GameRuntime runtime, string accountId, CancellationToken ct)
            => throw new InvalidOperationException("窗口测试不应采集图片。");
    }
}
