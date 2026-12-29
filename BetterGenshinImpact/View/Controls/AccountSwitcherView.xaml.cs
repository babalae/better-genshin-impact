using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls;

/// <summary>
/// 标题栏的账号切换器，DataContext 为 <see cref="BetterGenshinImpact.ViewModel.AccountSwitcherViewModel"/>。
/// </summary>
public partial class AccountSwitcherView : UserControl
{
    /// <summary>
    /// 初始化视图。
    /// </summary>
    public AccountSwitcherView()
    {
        InitializeComponent();
    }
}
