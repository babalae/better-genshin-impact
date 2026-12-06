using System.Windows.Controls;

namespace BetterGenshinImpact.View.Pages.QuestVoiceSettings;

/// <summary>自动配音设置窗口的“常规”页：配音语言、默认引擎、旅行者、设置步骤和配置检查；DataContext 继承自窗口的 QuestVoiceSettingsViewModel。</summary>
public partial class QuestVoiceGeneralPage : UserControl
{
    /// <summary>只建立视图，不访问网络或文件。</summary>
    public QuestVoiceGeneralPage() => InitializeComponent();
}
