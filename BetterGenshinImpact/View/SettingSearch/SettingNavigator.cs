using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using BetterGenshinImpact.Service.SettingSearch;
using Microsoft.Extensions.Logging;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.View.SettingSearch;

/// <summary>打开页面、展开卡片、滚动并高亮设置项。只在界面线程使用。</summary>
/// <param name="navigationService">导航服务</param>
/// <param name="serviceProvider">取得页面实例；页面都是单例，与导航控件显示的是同一个</param>
/// <param name="logger">日志</param>
public sealed class SettingNavigator(INavigationService navigationService, IServiceProvider serviceProvider, ILogger<SettingNavigator> logger)
    : ISettingNavigator
{
    /// <summary>目标停在可见区域的这个位置，上下文都看得到。</summary>
    private const double TargetViewportRatio = 0.25;

    /// <summary>等待页面加载的最长时间。</summary>
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(3);

    /// <summary>检查位置是否稳定的间隔、需要连续相同的次数和最多次数。卡片展开动画约 0.3 秒。</summary>
    private static readonly TimeSpan PositionCheckInterval = TimeSpan.FromMilliseconds(50);
    private const int RequiredStableChecks = 3, MaxPositionChecks = 30;

    /// <summary>两次位置相差不到这么多时视为没有移动。</summary>
    private const double PositionTolerance = 0.5;

    /// <summary>跳转序号，新的跳转开始后旧的不再继续。</summary>
    private int _version;

    /// <summary>当前的高亮，下一次跳转时移除。</summary>
    private SettingHighlightAdorner? _highlight;

    /// <inheritdoc />
    public void OpenPage(Type pageType)
    {
        _version++;
        _highlight?.Remove();
        navigationService.Navigate(pageType);
    }

    /// <inheritdoc />
    public async Task<SettingNavigationResult> NavigateAsync(SettingSearchEntry entry)
    {
        // 1. 打开页面
        OpenPage(entry.PageType);
        var version = _version;
        if (serviceProvider.GetService(entry.PageType) is not FrameworkElement page || !await WaitForLoadedAsync(page))
        {
            logger.LogWarning("设置搜索：页面 {Page} 没有加载", entry.PageType.Name);
            return SettingNavigationResult.NotFound;
        }
        if (version != _version) return SettingNavigationResult.Canceled;

        // 2. 查找设置项，展开它和外面的每一层卡片
        if (SettingElementLocator.Find(page, entry) is not { } node)
        {
            logger.LogWarning("设置搜索：在 {Page} 中没有找到 {Path}", entry.PageType.Name, string.Join(" › ", entry.Path));
            return SettingNavigationResult.NotFound;
        }
        foreach (var expander in node.Ancestors().Prepend(node).Select(item => item.Element).OfType<Expander>())
            expander.SetCurrentValue(Expander.IsExpandedProperty, true);

        // 3. 等展开动画结束后再滚动，否则位置会偏移
        var target = await WaitForStableTargetAsync(page, node, version);
        if (version != _version) return SettingNavigationResult.Canceled;
        if (target is null) return SettingNavigationResult.NotFound;

        // 4. 滚动并高亮
        var element = GetHighlightElement(target);
        ScrollIntoView(element);
        _highlight = SettingHighlightAdorner.Show(element);
        return target == node ? SettingNavigationResult.Located : SettingNavigationResult.Hidden;
    }

    /// <summary>
    /// 等待设置项的位置不再变化。展开动画只移动画面、不改变布局尺寸，因此比较的是实际显示位置。
    /// 设置项没有显示时，返回外面第一个显示的卡片。
    /// </summary>
    /// <param name="page">所在页面</param>
    /// <param name="node">设置项</param>
    /// <param name="version">本次跳转的序号，期间开始了新的跳转时提前结束</param>
    private async Task<SettingElementNode?> WaitForStableTargetAsync(FrameworkElement page, SettingElementNode node, int version)
    {
        SettingElementNode? target = null;
        var position = double.NaN;
        var stableChecks = 0;
        for (var index = 0; index < MaxPositionChecks && stableChecks < RequiredStableChecks; index++)
        {
            await Task.Delay(PositionCheckInterval);
            if (version != _version) return null;
            page.UpdateLayout();
            target = node.Ancestors().Prepend(node).FirstOrDefault(item => (item == node || item.IsCard) && IsShown(item.Element));
            if (target is null) continue;
            var current = ((FrameworkElement)target.Element).TransformToAncestor(page).Transform(new Point()).Y;
            // 第一次与 NaN 比较的结果为 false，从 0 开始计数
            stableChecks = Math.Abs(current - position) < PositionTolerance ? stableChecks + 1 : 0;
            position = current;
        }
        return target;
    }

    /// <summary>元素是否显示在界面上并占有空间。</summary>
    private static bool IsShown(DependencyObject element) => element is FrameworkElement { IsVisible: true, ActualHeight: > 0 };

    /// <summary>可展开的卡片只高亮标题部分，避免框住展开后的全部内容。</summary>
    private static FrameworkElement GetHighlightElement(SettingElementNode node)
    {
        var element = (FrameworkElement)node.Element;
        return element is CardExpander && FindVisualChild<ToggleButton>(element) is { ActualHeight: > 0 } header ? header : element;
    }

    /// <summary>把元素滚动到可见区域靠上的位置。</summary>
    private static void ScrollIntoView(FrameworkElement element)
    {
        if (FindVisualParent<ScrollViewer>(element) is not { } viewer) return;
        var top = element.TransformToAncestor(viewer).Transform(new Point()).Y;
        viewer.ScrollToVerticalOffset(viewer.VerticalOffset + top - viewer.ViewportHeight * TargetViewportRatio);
        // 高亮层依赖滚动后的位置
        viewer.UpdateLayout();
    }

    /// <summary>等待页面加载，超时返回 false。</summary>
    private static async Task<bool> WaitForLoadedAsync(FrameworkElement page)
    {
        if (page.IsLoaded) return true;
        var loaded = new TaskCompletionSource();
        RoutedEventHandler onLoaded = (_, _) => loaded.TrySetResult();
        page.Loaded += onLoaded;
        try
        {
            await Task.WhenAny(loaded.Task, Task.Delay(LoadTimeout));
            return page.IsLoaded;
        }
        finally
        {
            page.Loaded -= onLoaded;
        }
    }

    /// <summary>沿可视树向上查找。</summary>
    private static T? FindVisualParent<T>(DependencyObject element) where T : DependencyObject
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is T match) return match;
        }
        return null;
    }

    /// <summary>沿可视树向下查找第一个。</summary>
    private static T? FindVisualChild<T>(DependencyObject element) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            var child = VisualTreeHelper.GetChild(element, index);
            if ((child as T ?? FindVisualChild<T>(child)) is { } match) return match;
        }
        return null;
    }
}
