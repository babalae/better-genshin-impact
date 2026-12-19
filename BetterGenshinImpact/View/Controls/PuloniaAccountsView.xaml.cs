using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls;

/// <summary>账户窗口的内容：账户列表与所选账户的资料、自动切换、路线 CD、首领领奖和库存。</summary>
public partial class PuloniaAccountsView : UserControl
{
    /// <summary>加载账户视图；视图模型由窗口的 DataContext 提供。</summary>
    public PuloniaAccountsView() => InitializeComponent();
}
