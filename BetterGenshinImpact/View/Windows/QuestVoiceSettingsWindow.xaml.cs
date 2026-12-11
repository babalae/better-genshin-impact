using System.Windows;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.View.Windows;

/// <summary>自动配音设置窗口：左侧导航六个页面；DataContext 为单例设置模型，设置均自动保存。</summary>
public partial class QuestVoiceSettingsWindow : FluentWindow
{
    /// <summary>沿用 MusicSettingsWindow 的约定：构造注入模型并启用主题背景。</summary>
    public QuestVoiceSettingsWindow(QuestVoiceSettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        SourceInitialized += (_, _) => WindowHelper.TryApplySystemBackdrop(this);
    }

    /// <summary>“完成”只关闭窗口；保存由关闭后的草稿排空负责。</summary>
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
