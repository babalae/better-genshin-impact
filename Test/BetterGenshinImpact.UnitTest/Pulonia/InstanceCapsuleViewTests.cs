using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.View.Controls;
using BetterGenshinImpact.ViewModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>
/// 标题栏胶囊：实例正在做什么的文字规则，以及在 STA 线程实际实例化 XAML 并布局；不启动主程序、不显示窗口。
/// </summary>
public sealed class InstanceCapsuleViewTests
{
    /// <summary>账户目录：两个账户。</summary>
    private static readonly PuloniaGenshinAccountProfile[] Accounts =
        [new() { Name = "大号", Uid = "100000001" }, new() { Name = "小号", Uid = "100000002" }];

    /// <summary>文字规则：运行时显示账户与任务；只有一个账户或还没有确定账户时不显示账户；没有运行时显示实例名，不写“空闲”。</summary>
    [Fact]
    public void Activity_DescribesWhatIsHappening()
    {
        var activity = new InstanceActivity("主实例", BetterGiInstanceType.Primary);
        Assert.Equal(("没有在运行的任务", "主实例", false), (activity.StatusText, activity.ShortText, activity.HasAccount));

        activity.Update("每日一条龙", Accounts[1].Id, Accounts);
        Assert.Equal(("小号 正在做 每日一条龙", "小号", "小"), (activity.StatusText, activity.ShortText, activity.AvatarText));

        activity.Update("每日一条龙", null, Accounts);
        Assert.Equal(("正在做 每日一条龙", "每日一条龙", false), (activity.StatusText, activity.ShortText, activity.HasAccount));

        activity.Update("每日一条龙", Accounts[0].Id, [Accounts[0]]);
        Assert.Equal(("正在做 每日一条龙", false), (activity.StatusText, activity.HasAccount));

        activity.Update(null, null, Accounts);
        Assert.Equal(("没有在运行的任务", false), (activity.StatusText, activity.IsRunning));
    }

    /// <summary>
    /// 视图：收起时显示本窗口的账户、前三个在线子实例与“+N”；弹出层内容（不打开弹出窗口）单独布局，每个在线实例一行。
    /// </summary>
    [Fact]
    public Task View_InstantiatesAndLaysOut() => RunSta(() =>
    {
        // 1. 四个在线子实例，本窗口为“大号”、第一个子实例为“小号”运行
        var host = new CapsuleHost(ConnectedInstanceItem.CreateItems(Enumerable.Range(1, 4).Select(index => new InstanceEndpoint
        {
            InstanceType = BetterGiInstanceType.WebView, ProcessId = 3000 + index, WindowsSessionId = 1, InstanceName = "云" + index
        })));
        host.LocalActivity.Update("每日一条龙", Accounts[0].Id, Accounts);
        host.ConnectedChildInstances[0].Activity.Update("矿石采集", Accounts[1].Id, Accounts);

        // 2. 收起状态
        var view = new InstanceCapsuleView { DataContext = host };
        Layout(view, 600, 48);
        Assert.True(view.ActualWidth > 0);
        var texts = VisibleTexts(view);
        Assert.Contains("大号", texts);
        Assert.Contains("大", texts);
        Assert.Contains("小", texts);
        Assert.Contains("+1", texts);

        // 3. 弹出层内容：本窗口一行加四个子实例各一行
        var flyout = Assert.Single(LogicalDescendants(view).OfType<Wpf.Ui.Controls.Flyout>());
        var content = Assert.IsType<StackPanel>(flyout.Content);
        content.DataContext = host;
        Layout(content, 360, 600);
        texts = VisibleTexts(content);
        Assert.Contains("大号 正在做 每日一条龙", texts);
        Assert.Contains("小号 正在做 矿石采集", texts);
        Assert.Equal(3, texts.Count(text => text == "没有在运行的任务"));
        Assert.Contains("云原神 · 云4", texts);
        Assert.Contains("执行记录", texts);
        Assert.Contains("管理账户", texts);

        // 4. 没有运行、也没有子实例在线时仍显示，文字为实例名
        var idle = new InstanceCapsuleView { DataContext = new CapsuleHost([]) };
        Layout(idle, 600, 48);
        Assert.Contains("主实例", VisibleTexts(idle));
    });

    /// <summary>可见文本块的文字（不要求已显示窗口，按各级 Visibility 判断）。</summary>
    /// <param name="root">起点</param>
    private static string[] VisibleTexts(DependencyObject root)
        => VisualChildren(root).OfType<TextBlock>().Select(GetText).Where(text => text.Length > 0).ToArray();

    /// <summary>文本块的文字；直接设置 Text 与由 Inlines 组成的都能读取。</summary>
    /// <param name="block">文本块</param>
    private static string GetText(TextBlock block)
        => new TextRange(block.ContentStart, block.ContentEnd).Text;

    /// <summary>按给定尺寸测量与排列，并完成一次布局。</summary>
    /// <param name="element">要布局的元素</param>
    /// <param name="width">可用宽度</param>
    /// <param name="height">可用高度</param>
    private static void Layout(FrameworkElement element, double width, double height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }

    /// <summary>遍历实际模板生成的控件，跳过收起的部分。</summary>
    /// <param name="parent">起点</param>
    private static IEnumerable<DependencyObject> VisualChildren(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is UIElement { Visibility: not Visibility.Visible })
                continue;
            yield return child;
            foreach (var descendant in VisualChildren(child)) yield return descendant;
        }
    }

    /// <summary>遍历逻辑树；弹出层未打开时只能经逻辑树找到。</summary>
    /// <param name="parent">起点</param>
    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in LogicalDescendants(child)) yield return descendant;
        }
    }

    /// <summary>在 STA 线程执行，完成后结束该线程的调度器。</summary>
    /// <param name="action">测试内容</param>
    private static Task RunSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    /// <summary>主窗口视图模型中胶囊绑定的部分；完整的主窗口视图模型依赖主程序的服务，测试不构造它。</summary>
    /// <param name="children">在线子实例</param>
    private sealed class CapsuleHost(IReadOnlyList<ConnectedInstanceItem> children)
    {
        /// <summary>本窗口正在做什么。</summary>
        public InstanceActivity LocalActivity { get; } = new("主实例", BetterGiInstanceType.Primary);

        /// <summary>全部在线子实例。</summary>
        public IReadOnlyList<ConnectedInstanceItem> ConnectedChildInstances { get; } = children;

        /// <summary>直接展示的在线子实例。</summary>
        public IReadOnlyList<ConnectedInstanceItem> VisibleConnectedChildInstances => ConnectedInstanceItem.GetVisibleItems(ConnectedChildInstances);

        /// <summary>收进“+N”的数量。</summary>
        public int ConnectedInstanceOverflowCount => ConnectedInstanceItem.GetOverflowCount(ConnectedChildInstances);

        /// <summary>是否有在线子实例。</summary>
        public bool HasConnectedChildInstances => ConnectedChildInstances.Count > 0;

        /// <summary>是否显示“+N”。</summary>
        public bool HasConnectedInstanceOverflow => ConnectedInstanceOverflowCount > 0;

        /// <summary>胶囊是否展开。</summary>
        public bool IsCapsuleOpen { get; set; }

        /// <summary>胶囊中的各个命令，测试不执行。</summary>
        public IRelayCommand OpenCapsuleCommand { get; } = new RelayCommand(() => { });

        /// <summary>停止本窗口的运行。</summary>
        public IRelayCommand StopLocalRunCommand => OpenCapsuleCommand;

        /// <summary>打开执行记录窗口。</summary>
        public IRelayCommand ShowHistoryCommand => OpenCapsuleCommand;

        /// <summary>打开账户窗口。</summary>
        public IRelayCommand ManageAccountsCommand => OpenCapsuleCommand;

        /// <summary>打开子实例。</summary>
        public IRelayCommand ActivateConnectedInstanceCommand => OpenCapsuleCommand;

        /// <summary>关闭子实例。</summary>
        public IRelayCommand CloseConnectedInstanceCommand => OpenCapsuleCommand;
    }
}
