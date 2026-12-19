using System.Windows.Controls;

namespace BetterGenshinImpact.View.Pages.QuestVoiceSettings;

/// <summary>自动配音设置窗口的“高级”页：检测间隔、超时、角色目录文件和缓存；DataContext 继承自窗口的 QuestVoiceSettingsViewModel。</summary>
public partial class QuestVoiceAdvancedPage : UserControl
{
    /// <summary>只建立视图，不访问网络或文件。</summary>
    public QuestVoiceAdvancedPage() => InitializeComponent();
}
