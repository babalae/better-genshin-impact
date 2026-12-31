using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls;

/// <summary>
/// 提示刚按游戏里的 UID 自动添加了账号，可以改名或撤销。
/// </summary>
public partial class AccountDiscoveredView : UserControl
{
    /// <summary>
    /// 加载界面；数据由主窗口绑定账号切换器的视图模型。
    /// </summary>
    public AccountDiscoveredView()
    {
        InitializeComponent();
    }
}
