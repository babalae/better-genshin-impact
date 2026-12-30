using System.Linq;
using System.Windows;
using BetterGenshinImpact.Core.Script.Settings;
using BetterGenshinImpact.View.Controls;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using BetterGenshinImpact.ViewModel.Windows.Pulonia;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.View.Windows.Pulonia;

/// <summary>
/// 共享设置、路线 CD、运行预览与 JS 脚本设置窗口；在视图层创建窗口，结果交回视图模型提交。
/// </summary>
public sealed class PuloniaTaskSettingsDialogs : IPuloniaTaskSettingsDialogs
{
    /// <inheritdoc />
    public void EditSharedSettings(PuloniaSharedSettingsEditorViewModel editor)
    {
        var window = new PuloniaSharedSettingsWindow(editor) { Owner = GetOwner() };
        try
        {
            window.ShowDialog();
        }
        finally
        {
            editor.Dispose();
        }
    }

    /// <inheritdoc />
    public PuloniaTaskSettingsDialogResult? EditRouteCooldown(PuloniaRouteCooldownViewModel draft, bool isLeaf)
    {
        var restore = false;
        PromptDialog? dialog = null;
        var config = new PromptDialogConfig
        {
            ShowLeftButton = true,
            LeftButtonText = "恢复继承",
            LeftButtonClick = (_, _) => { restore = true; dialog!.DialogResult = true; }
        };
        dialog = new PromptDialog(isLeaf ? "仅整份路线执行成功后记录时间；修改规则会按新规则重算已有 CD。"
                : "此配置由下级地图追踪任务整体继承，子任务可单独覆盖。",
            "路线 CD", new PuloniaRouteCooldownView { DataContext = draft }, null, config)
        {
            Owner = GetOwner(),
            Width = 580, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        return dialog.ShowDialog() == true ? new PuloniaTaskSettingsDialogResult(null, restore) : null;
    }

    /// <inheritdoc />
    public bool ShowRunPreview(PuloniaTaskRunPreviewViewModel viewModel)
    {
        var window = new PuloniaTaskRunPreviewWindow(viewModel) { Owner = GetOwner() };
        window.ShowDialog();
        return viewModel.StartRequested;
    }

    /// <inheritdoc />
    public JObject? EditJavaScriptSettings(PuloniaJsScriptSettingsDialogViewModel viewModel)
        => PuloniaJsScriptSettingsDialog.Show(viewModel, GetOwner());

    /// <inheritdoc />
    public string? EditJavaScriptHtmlSettings(ScriptSettingsEditRequest request)
        => JsScriptHtmlSettingsWindow.Show(request, GetOwner());

    /// <summary>以当前活动窗口为所有者，使窗口显示在打开它的窗口之上。</summary>
    private static Window GetOwner()
        => Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive)
           ?? Application.Current.MainWindow;
}
