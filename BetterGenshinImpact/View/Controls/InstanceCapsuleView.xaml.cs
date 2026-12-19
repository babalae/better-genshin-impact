using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls;

/// <summary>
/// 标题栏胶囊：收起时显示本窗口和各在线子实例正在做什么，展开后每个在线实例一行。DataContext 为 MainWindowViewModel。
/// </summary>
public partial class InstanceCapsuleView : UserControl
{
    /// <summary>
    /// 初始化视图。
    /// </summary>
    public InstanceCapsuleView()
    {
        InitializeComponent();
    }
}
