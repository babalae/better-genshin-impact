using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls;

/// <summary>
/// “为谁运行”的账号多选与运行方式，DataContext 为 <see cref="BetterGenshinImpact.ViewModel.Games.AccountRunSelectionViewModel"/>。
/// </summary>
public partial class AccountRunSelectionView : UserControl
{
    /// <summary>
    /// 初始化视图。
    /// </summary>
    public AccountRunSelectionView()
    {
        InitializeComponent();
    }
}
