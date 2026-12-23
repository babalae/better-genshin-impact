using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.SmallDisplay;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>软件设置页中连接和管理 SD2 小屏幕的状态。</summary>
public sealed partial class SmallDisplaySettingsViewModel : ObservableObject
{
    /// <summary>负责配对与持续发送。</summary>
    private readonly SmallDisplayService _display;

    /// <summary>标题和状态文案按当前界面语言展示。</summary>
    private readonly I18nService _i18n;

    /// <summary>用户填写的小屏幕地址。</summary>
    [ObservableProperty]
    private string _address = string.Empty;

    /// <summary>屏幕当前显示的六位数字。</summary>
    [ObservableProperty]
    private string _pairCode = string.Empty;

    /// <summary>最近一次配对或解绑的反馈。</summary>
    [ObservableProperty]
    private string _feedback = string.Empty;

    /// <summary>配对与解除配对共用操作状态。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PairCommand))]
    [NotifyCanExecuteChangedFor(nameof(UnpairCommand))]
    private bool _busy;

    /// <summary>设置页绑定现有配对记录与发送开关。</summary>
    public SmallDisplayConfig Config => _display.Settings;

    /// <summary>只有主实例管理这一台 SD2。</summary>
    public bool CanManage => _display.IsPrimary;

    /// <summary>后台连接状态。</summary>
    public string LinkStatus => _i18n.Translate(CanManage ? _display.LinkText : "请在 BetterGI 主窗口设置小屏幕");

    /// <summary>加载持久配对设置，并监听连接状态。</summary>
    public SmallDisplaySettingsViewModel(SmallDisplayService display, I18nService i18n)
    {
        _display = display;
        _i18n = i18n;
        Address = Config.Connection?.Address ?? string.Empty;
        _display.LinkChanged += RefreshLinkStatus;
    }

    /// <summary>通知界面读取最新连接状态。</summary>
    private void RefreshLinkStatus()
    {
        _ = Application.Current?.Dispatcher.InvokeAsync(() => OnPropertyChanged(nameof(LinkStatus)));
    }

    /// <summary>控制连接按钮，防止操作重入。</summary>
    private bool CanChangePairing() => CanManage && !Busy;

    /// <summary>向小屏幕提交配对码，已配对同一设备时也可以更新其 IP。</summary>
    [RelayCommand(CanExecute = nameof(CanChangePairing))]
    private async Task PairAsync()
    {
        await UpdatePairingAsync(async ct =>
        {
            await _display.PairAsync(Address, PairCode, ct);
            Address = Config.Connection?.Address ?? Address;
            PairCode = string.Empty;
        });
    }

    /// <summary>解除当前局域网配对。</summary>
    [RelayCommand(CanExecute = nameof(CanChangePairing))]
    private Task UnpairAsync() => UpdatePairingAsync(_display.UnpairAsync);

    /// <summary>处理配对反馈，保持设置页可继续操作。</summary>
    private async Task UpdatePairingAsync(Func<CancellationToken, Task> operation)
    {
        Busy = true;
        Feedback = string.Empty;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        try
        {
            await operation(timeout.Token);
        }
        catch (IOException ex)
        {
            Feedback = _i18n.Translate(ex.Message);
        }
        catch (Exception)
        {
            Feedback = _i18n.Translate("连接小屏幕失败，请核对小屏幕的 Wi-Fi 和 IP 地址。");
        }
        finally
        {
            Busy = false;
        }
    }
}
