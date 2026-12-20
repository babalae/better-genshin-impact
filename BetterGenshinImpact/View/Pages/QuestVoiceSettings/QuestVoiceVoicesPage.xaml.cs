using System.Windows.Controls;

namespace BetterGenshinImpact.View.Pages.QuestVoiceSettings;

/// <summary>自动配音设置窗口的“声线”页：新建、编辑、试听和删除声线；DataContext 继承自窗口的 QuestVoiceSettingsViewModel。</summary>
public partial class QuestVoiceVoicesPage : UserControl
{
    /// <summary>只建立视图，不访问网络或文件。</summary>
    public QuestVoiceVoicesPage() => InitializeComponent();
}
