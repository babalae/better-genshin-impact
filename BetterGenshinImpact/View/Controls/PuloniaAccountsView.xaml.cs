using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls;

/// <summary>“管理账号”窗口的内容：账号列表与所选账号的资料、自动切换、路线 CD、首领领奖和库存。</summary>
public partial class PuloniaAccountsView : UserControl
{
    /// <summary>加载账号视图；视图模型由窗口的 DataContext 提供。</summary>
    public PuloniaAccountsView() => InitializeComponent();
}
