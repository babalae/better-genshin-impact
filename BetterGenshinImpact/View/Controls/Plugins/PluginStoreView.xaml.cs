using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls.Plugins;

/// <summary>
/// 插件页“商店”标签：DataContext 由插件页绑定为 PluginStoreViewModel，自身不持有状态。
/// </summary>
public partial class PluginStoreView : UserControl
{
    /// <summary>
    /// 创建视图。
    /// </summary>
    public PluginStoreView()
    {
        InitializeComponent();
    }
}
