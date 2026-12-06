using System.Windows.Controls;

namespace BetterGenshinImpact.View.Controls;

/// <summary>定时触发的执行时间编辑控件：简单设置为主，可切换为 Cron 表达式。</summary>
public partial class PuloniaScheduleEditor : UserControl
{
    /// <summary>初始化执行时间编辑控件。</summary>
    public PuloniaScheduleEditor() => InitializeComponent();
}
