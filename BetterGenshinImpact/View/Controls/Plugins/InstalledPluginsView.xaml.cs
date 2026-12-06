using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls.Plugins;

/// <summary>
/// 插件页“已安装”标签：DataContext 继承插件页的 PluginsPageViewModel，自身不持有状态。
/// </summary>
public partial class InstalledPluginsView : UserControl
{
    /// <summary>
    /// 创建视图。
    /// </summary>
    public InstalledPluginsView()
    {
        InitializeComponent();
    }
}
