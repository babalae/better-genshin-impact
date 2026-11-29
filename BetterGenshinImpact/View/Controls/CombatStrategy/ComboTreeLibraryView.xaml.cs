using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls.CombatStrategy;

/// <summary>
/// 已保存连招树的列表视图：按配队分组罗列，可切换选中、删除、打开目录。
/// DataContext 为 <see cref="ViewModel.Controls.CombatStrategy.ComboTreeLibraryViewModel"/>，
/// 策略选择器与任务设置页共用
/// </summary>
public partial class ComboTreeLibraryView : UserControl
{
    /// <summary>初始化视图组件。</summary>
    public ComboTreeLibraryView() => InitializeComponent();
}
