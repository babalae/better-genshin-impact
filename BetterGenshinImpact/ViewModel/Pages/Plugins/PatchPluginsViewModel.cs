using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.Plugins.Hosting;
using BetterGenshinImpact.Core.Plugins.Patching;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.Notification;
using BetterGenshinImpact.Service.Notification.Model.Enum;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using static BetterGenshinImpact.ViewModel.Pages.Plugins.PluginText;

namespace BetterGenshinImpact.ViewModel.Pages.Plugins;

/// <summary>
/// 补丁插件需要重启才能完成的操作：启用、停用后询问是否重启，以及安全模式的提示和处理。
/// 由主窗口（启动时提示）和插件页共用。见 Docs/design/patch-plugin.md 第 8、9 节。
/// </summary>
public sealed partial class PatchPluginsViewModel : ObservableObject
{
    /// <summary>
    /// 插件宿主。
    /// </summary>
    private readonly PluginManager _manager;

    /// <summary>
    /// 本次启动的补丁插件加载结果。
    /// </summary>
    private readonly PatchSession _session;

    /// <summary>
    /// 是否处于安全模式，且有补丁插件因此没有加载。只在主实例显示：安全模式由主实例管理。
    /// </summary>
    [ObservableProperty]
    private bool _isSafeMode;

    /// <summary>
    /// 创建 ViewModel。
    /// </summary>
    public PatchPluginsViewModel(PluginManager manager, PatchSession session)
    {
        _manager = manager;
        _session = session;
        _isSafeMode = session is { SafeMode: not PatchSafeModeReason.None, OwnsStartupGuard: true };
    }

    /// <summary>
    /// 安全模式的说明：原因和没有加载的插件。
    /// </summary>
    public string SafeModeMessage
    {
        get
        {
            var reason = _session.SafeMode == PatchSafeModeReason.CommandLine
                ? T("已按启动参数进入安全模式，以下补丁插件没有加载：")
                : T("上次启动没有完成，已进入安全模式，以下补丁插件没有加载：");
            return reason + string.Join("、", _session.Suspended.Select(p => $"{p.Name} {p.Version}"));
        }
    }

    /// <summary>
    /// 主窗口加载完成后提示安全模式，让用户选择重新加载还是停用；不选择时保持安全模式，之后可以在插件页处理。
    /// 由命令行启动任务时不弹窗，只发送通知，任务照常执行。
    /// </summary>
    public async Task PromptSafeModeAsync()
    {
        if (!IsSafeMode)
        {
            return;
        }

        if (CommandLineOptions.Instance.HasTaskArgs)
        {
            Notify.Event(NotificationEvent.PluginSafeMode).Error(SafeModeMessage);
            return;
        }

        var choice = await ThemedMessageBox.ChooseAsync(
            F("{0}\n\n重新加载后如果仍然无法启动，请停用最近安装或更新的补丁插件。也可以稍后在插件页处理。", SafeModeMessage),
            T("安全模式"), T("重新加载并重启"), T("停用这些插件"), T("稍后处理"), ThemedMessageBox.MessageBoxIcon.Warning);
        switch (choice)
        {
            case MessageBoxResult.Yes:
                ReloadAndRestart();
                break;
            case MessageBoxResult.No:
                await DisableSuspendedAsync();
                break;
        }
    }

    /// <summary>
    /// 补丁插件启用或停用后询问是否立即重启。
    /// </summary>
    /// <param name="entry">刚启用或停用的补丁插件。</param>
    public async Task OfferRestartAsync(PluginEntry entry)
    {
        // 与正在运行的状态一致（例如停用后又重新启用）时不需要重启
        if (entry.IsEnabledInConfig == (entry.State == PluginState.Enabled))
        {
            return;
        }

        var message = entry.IsEnabledInConfig
            ? F("补丁插件“{0}”将在重启 BetterGI 后启用。", entry.Manifest.Name)
            : F("补丁插件“{0}”将在重启 BetterGI 后停用。", entry.Manifest.Name);
        if (await ThemedMessageBox.QuestionAsync(message + "\n\n" + T("是否立即重启？正在运行的任务会被中断。"), T("补丁插件"))
            == MessageBoxResult.Yes)
        {
            ReloadAndRestart();
        }
    }

    /// <summary>
    /// 结束安全模式并重启，下次启动加载全部已启用的补丁插件。
    /// </summary>
    [RelayCommand]
    private void ReloadAndRestart()
    {
        _session.EndSafeMode();
        try
        {
            SystemControl.RestartApplication([], graceful: true);
        }
        catch (Exception e)
        {
            _ = ThemedMessageBox.ErrorAsync(F("重启失败，请手动重启 BetterGI：{0}", e.Message), T("补丁插件"));
        }
    }

    /// <summary>
    /// 停用因安全模式没有加载的补丁插件，并结束安全模式。它们本次没有加载，不需要重启。
    /// </summary>
    [RelayCommand]
    private async Task DisableSuspendedAsync()
    {
        foreach (var entry in _manager.Plugins.Where(p => p.State == PluginState.Suspended).ToList())
        {
            await _manager.DisableAsync(entry);
        }

        _session.EndSafeMode();
        IsSafeMode = false;
    }
}
