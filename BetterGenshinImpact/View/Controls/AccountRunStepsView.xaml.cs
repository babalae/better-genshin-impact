using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls;

/// <summary>
/// 说明会怎么运行，DataContext 为 <see cref="BetterGenshinImpact.ViewModel.Games.AccountRunStep"/> 的列表。
/// </summary>
public partial class AccountRunStepsView : UserControl
{
    /// <summary>
    /// 初始化视图。
    /// </summary>
    public AccountRunStepsView()
    {
        InitializeComponent();
    }
}
