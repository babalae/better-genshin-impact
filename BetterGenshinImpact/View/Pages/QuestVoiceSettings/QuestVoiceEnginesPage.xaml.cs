using System.Windows.Controls;

namespace BetterGenshinImpact.View.Pages.QuestVoiceSettings;

/// <summary>自动配音设置窗口的“语音引擎”页：四个引擎的连接、默认声音、参数和试听；DataContext 继承自窗口的 QuestVoiceSettingsViewModel。</summary>
public partial class QuestVoiceEnginesPage : UserControl
{
    /// <summary>只建立视图，不访问网络或文件。</summary>
    public QuestVoiceEnginesPage() => InitializeComponent();
}
