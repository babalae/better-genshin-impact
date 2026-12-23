using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.View.Windows.Pulonia;

/// <summary>一条龙的“定时与热键”窗口，内容与任务计划页的“触发方式”页签共用同一视图。</summary>
public partial class PuloniaTriggerSettingsWindow : FluentWindow
{
    /// <summary>使用已指定计划的触发配置建立窗口。</summary>
    /// <param name="triggers">触发配置视图模型，由调用方释放。</param>
    public PuloniaTriggerSettingsWindow(PuloniaPlanTriggersViewModel triggers)
    {
        DataContext = triggers;
        InitializeComponent();
        Title = I18nService.Instance.Translate("定时与热键") + " · " + triggers.Document?.Name;
        SourceInitialized += (_, _) => WindowHelper.TryApplySystemBackdrop(this);
    }
}
