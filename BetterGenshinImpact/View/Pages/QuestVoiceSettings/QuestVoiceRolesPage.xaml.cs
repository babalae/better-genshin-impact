using System.Windows.Controls;

namespace BetterGenshinImpact.View.Pages.QuestVoiceSettings;

/// <summary>自动配音设置窗口的“角色”页：旅行者、旁白、其他角色以及具体角色的声线分配；DataContext 继承自窗口的 QuestVoiceSettingsViewModel。</summary>
public partial class QuestVoiceRolesPage : UserControl
{
    /// <summary>只建立视图，不访问网络或文件。</summary>
    public QuestVoiceRolesPage() => InitializeComponent();
}
