using System.Windows;
using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls.Plugins;

/// <summary>
/// 插件详情页：DataContext 由插件页绑定为 PluginDetailViewModel，自身不持有状态。
/// </summary>
public partial class PluginDetailView : UserControl
{
    /// <summary>
    /// 创建视图。
    /// </summary>
    public PluginDetailView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    /// <summary>
    /// 每次打开详情都会新建视图（关闭时插件页丢弃详情）。页面滚动位置沿用列表中的位置，
    /// 这里把详情顶部滚入可见区域，从“返回”按钮和封面开始显示。纯界面行为，不涉及 ViewModel。
    /// </summary>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        BringIntoView(new Rect(0, 0, ActualWidth, 1));
    }
}
