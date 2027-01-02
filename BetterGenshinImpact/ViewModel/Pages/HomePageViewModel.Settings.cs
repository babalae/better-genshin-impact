using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.Runtime.WebPage;
using BetterGenshinImpact.GameTask.Runtime.Win32;
using BetterGenshinImpact.Genshin.Paths;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Helpers.Extensions;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Model;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.View.Pages.View;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.View;
using BetterGenshinImpact.ViewModel.Games;
using BetterGenshinImpact.ViewModel.Pages.View;
using BetterGenshinImpact.ViewModel.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fischless.GameCapture;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Windows.System;
using Wpf.Ui.Controls;
using Wpf.Ui.Violeta.Controls;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>
/// 启动页中所选地方的设置：截图方式、启动参数、网页版云原神的登录和缓存等。
/// </summary>
public partial class HomePageViewModel
{
    [ObservableProperty] private IEnumerable<EnumItem<CaptureModes>> _modeNames = EnumExtensions.ToEnumItems<CaptureModes>();

    [ObservableProperty] private string? _selectedMode = CaptureModes.BitBlt.ToString();

    [ObservableProperty] private InferenceDeviceType[] _inferenceDeviceTypes = InferenceDeviceTypeExtensions.Selectable.ToArray();

    private readonly GameRuntimeService _gameRuntimeService;
    private readonly Win32RuntimeProvider _win32RuntimeProvider;
    private readonly ChildSessionService _childSessionService;
    private readonly InferenceRuntimeService _inferenceRuntime;
    private readonly HardwareAccelerationViewModelFactory _hardwareAccelerationFactory;

    /// <summary>
    /// 已经处理过的截图方式；下拉框在页面加载时也会触发变化，据此忽略。
    /// </summary>
    private (string Local, CloudWebCaptureMode Cloud) _appliedCaptureModes;

    /// <summary>
    /// 已经统计过网页版云原神数据的账号；为 null 时下次刷新重新统计。
    /// </summary>
    private string? _measuredCloudAccountId;

    /// <summary>
    /// 当前账号的网页版云原神登录状态说明。
    /// </summary>
    [ObservableProperty] private string _cloudLoginText = "";

    /// <summary>
    /// 当前账号的网页版云原神网页缓存大小。
    /// </summary>
    [ObservableProperty] private string _cloudCacheText = "";

    /// <summary>
    /// 当前账号是否打开过网页版云原神，有数据可以清理。
    /// </summary>
    [ObservableProperty] private bool _hasCloudData;

    [RelayCommand]
    private void OpenChildSessionWindow()
    {
        _childSessionService.ShowWindow();
    }

    /// <summary>
    /// 统计当前账号的网页版云原神数据。文件较多，只在显示网页版云原神设置时统计一次。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    private async Task RefreshCloudDataAsync(string accountId)
    {
        if (Place != GamePlace.Cloud || _measuredCloudAccountId == accountId)
        {
            return;
        }

        _measuredCloudAccountId = accountId;
        HasCloudData = CloudGameDataStore.HasData(accountId);
        CloudLoginText = HasCloudData
            ? T("已经登录过，启动后自动进入")
            : T("第一次启动时登录。网页版云原神里的按键和语言要与本机一致");
        var size = await Task.Run(() => CloudGameDataStore.GetCacheFolders(accountId).Sum(folder => StorageFileOperations.Measure(folder)));
        CloudCacheText = ByteSizeFormatter.Format(size);
    }

    /// <summary>
    /// 清除网页版云原神的登录状态，再打开重新登录。
    /// </summary>
    [RelayCommand]
    private async Task ReloginCloudAsync()
    {
        var accountId = _games.CurrentAccountId;
        if (!await ThemedMessageBox.ConfirmAsync(T("会退出网页版云原神现在的登录，然后打开登录页面。"), T("重新登录网页版云原神"), T("重新登录")))
        {
            return;
        }

        if (await ChangeCloudDataAsync(accountId, () => CloudGameDataStore.Delete(accountId)))
        {
            await _games.OpenAsync(accountId);
        }
    }

    /// <summary>
    /// 清理网页版云原神的网页缓存，保留登录状态。
    /// </summary>
    [RelayCommand]
    private async Task ClearCloudCacheAsync()
    {
        var accountId = _games.CurrentAccountId;
        if (CloudGameDataStore.IsRunning(accountId)
            && !await ThemedMessageBox.ConfirmAsync(T("清理缓存需要先关闭网页版云原神，正在做的任务也会停止。"), T("清理网页版云原神缓存"), T("关闭并清理")))
        {
            return;
        }

        await ChangeCloudDataAsync(accountId, () => CloudGameDataStore.ClearCache(accountId));
    }

    /// <summary>
    /// 关闭网页版云原神后修改它的数据，并重新统计。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <param name="change">修改数据</param>
    /// <returns>是否成功；失败已经提示过</returns>
    private async Task<bool> ChangeCloudDataAsync(string accountId, Action change)
    {
        try
        {
            if (_games.Find(accountId) is { Place: GamePlace.Cloud })
            {
                await _games.ExecuteAsync(accountId, GameActionKind.Close);
            }

            await Task.Run(change);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _logger.LogWarning(exception, "修改网页版云原神数据失败");
            await ThemedMessageBox.WarningAsync(exception.Message, T("操作没有完成"));
            return false;
        }
        finally
        {
            _measuredCloudAccountId = null;
            _refresh.Request();
        }
    }

    /// <summary>
    /// 切换截图方式。本机立即重新开始截图，桌面分身和网页版云原神在下次打开时使用。
    /// </summary>
    [RelayCommand]
    private async Task OnCaptureModeDropDownChanged()
    {
        var modes = (Config.CaptureMode, Config.CloudWebCaptureMode);
        if (_appliedCaptureModes == modes)
        {
            return;
        }

        _appliedCaptureModes = modes;
        var accountId = _games.CurrentAccountId;
        if (_games.Find(accountId) is not { State: GameState.Ready or GameState.Busy } game)
        {
            return;
        }

        if (game.Place != GamePlace.Local)
        {
            Toast.Information(T("关闭游戏后再打开就会生效"));
            return;
        }

        // 启动的情况下重启
        _logger.LogInformation("► 切换捕获模式至[{Mode}]，截图器自动重启...", Config.CaptureMode);
        await _games.ExecuteAsync(accountId, GameActionKind.Detach);
        await _games.OpenAsync(accountId);
    }

    // [RelayCommand]
    // private void OnInferenceDeviceTypeDropDownChanged(string value)
    // {
    // }

    [RelayCommand]
    private void OnStartCaptureTest()
    {
        var picker = new PickerWindow(true);

        if (picker.PickCaptureTarget(new WindowInteropHelper(UIDispatcherHelper.MainWindow).Handle, out var hWnd))
        {
            if (hWnd != IntPtr.Zero)
            {
                var captureWindow = new CaptureTestWindow();
                captureWindow.StartCapture(hWnd, Config.CaptureMode.ToCaptureMode());
                captureWindow.Show();
            }
            else
            {
                ThemedMessageBox.Error(I18nService.Instance.Translate("选择的窗体句柄为空"));
            }
        }
    }

    [RelayCommand]
    private void OnManualPickWindow()
    {
        var picker = new PickerWindow();
        if (picker.PickCaptureTarget(new WindowInteropHelper(UIDispatcherHelper.MainWindow).Handle, out var hWnd))
        {
            if (hWnd != IntPtr.Zero)
            {
                // 已在运行时与改造前一致：不做任何事
                if (!_gameRuntimeService.IsRunning)
                {
                    _gameRuntimeService.Start(_win32RuntimeProvider.AttachTo(hWnd));
                }
            }
            else
            {
                ThemedMessageBox.Error(I18nService.Instance.Translate("选择的窗体句柄为空！"));
            }
        }
    }

    [RelayCommand]
    private async Task OpenDisplayAdvancedGraphicsSettingsAsync()
    {
        // ms-settings:display
        // ms-settings:display-advancedgraphics
        // ms-settings:display-advancedgraphics-default
        await Launcher.LaunchUriAsync(new Uri("ms-settings:display-advancedgraphics"));
    }

    [RelayCommand]
    public void OnGoToWikiUrl()
    {
        Process.Start(new ProcessStartInfo("https://www.bettergi.com/doc.html") { UseShellExecute = true });
    }

    /// <summary>
    /// 打开触发器间隔调整文档
    /// </summary>
    [RelayCommand]
    private void GoToTriggerIntervalDocUrl()
    {
        Process.Start(new ProcessStartInfo("https://www.bettergi.com/feats/timer/") { UseShellExecute = true });
    }

    [RelayCommand]
    private void OnTest()
    {
        // var result = OcrFactory.Paddle.OcrResult(new Mat(@"E:\HuiTask\更好的原神\自动秘境\自动战斗\队伍识别\x2.png", ImreadModes.Grayscale));
        // foreach (var region in result.Regions)
        // {
        //     Debug.WriteLine($"{region.Text}");
        // }

        //try
        //{
        //    YoloV8 predictor = new(Global.Absolute("Assets\\Model\\Fish\\bgi_fish.onnx"));
        //    using var memoryStream = new MemoryStream();
        //    new Bitmap(Global.Absolute("test_yolo.png")).Save(memoryStream, ImageFormat.Bmp);
        //    memoryStream.Seek(0, SeekOrigin.Begin);
        //    var result = predictor.Detect(memoryStream);
        //    ThemedMessageBox.Show(JsonSerializer.Serialize(result));
        //}
        //catch (Exception e)
        //{
        //    ThemedMessageBox.Show(e.StackTrace);
        //}

        // Mat tar = new(@"E:\HuiTask\更好的原神\自动剧情\自动邀约\selected.png", ImreadModes.Grayscale);
        //  var mask = OpenCvCommonHelper.CreateMask(tar, new Scalar(0, 0, 0));
        // var src = new Mat(@"E:\HuiTask\更好的原神\自动剧情\自动邀约\Clip_20240309_135839.png", ImreadModes.Grayscale);
        // var src2 = src.Clone();
        // var res = MatchTemplateHelper.MatchOnePicForOnePic(src, mask);
        // // 把结果画到原图上
        // foreach (var t in res)
        // {
        //     Cv2.Rectangle(src2, t, new Scalar(0, 0, 255));
        // }
        //
        // Cv2.ImWrite(@"E:\HuiTask\更好的原神\自动剧情\自动邀约\x1.png", src2);
    }

    /// <summary>
    /// 首页展示的启动参数摘要
    /// </summary>
    [ObservableProperty]
    private string _genshinStartArgsSummary = string.Empty;

    private void RefreshGenshinStartArgsSummary()
    {
        GenshinStartArgsSummary = GenshinStartArgsViewModel.GetSummary(Config.GenshinStartConfig.GenshinStartArgs);
    }

    [RelayCommand]
    private void OpenGenshinStartArgsWindow()
    {
        var window = new GenshinStartArgsWindow(new GenshinStartArgsViewModel(Config.GenshinStartConfig, IsDesktop))
        {
            Owner = Application.Current.MainWindow
        };
        window.ShowDialog();
        RefreshGenshinStartArgsSummary();
    }

    [RelayCommand]
    public void SelectInstallPath()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "原神|YuanShen.exe;GenshinImpact.exe|可执行文件|*.exe|所有文件|*.*"
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var path = dialog.FileName;
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        Config.GenshinStartConfig.InstallPath = path;
    }

    private void ReadGameInstallPath()
    {
        // 检查用户是否配置了原神安装目录，如果没有，尝试从注册表中读取
        if (string.IsNullOrEmpty(Config.GenshinStartConfig.InstallPath))
        {
            Task.Run(async () =>
            {
                var p1 = RegistryGameLocator.GetDefaultGameInstallPath();
                if (!string.IsNullOrEmpty(p1))
                {
                    Config.GenshinStartConfig.InstallPath = p1;
                }
                else
                {
                    var p2 = await UnityLogGameLocator.LocateSingleGamePathAsync();
                    if (!string.IsNullOrEmpty(p2))
                    {
                        Config.GenshinStartConfig.InstallPath = p2;
                    }
                }
            });
        }
    }

    [RelayCommand]
    public void OnOpenHardwareAccelerationSettings()
    {
        var viewModel = _hardwareAccelerationFactory.Create();
        var dialogWindow = new FluentWindow
        {
            Title = I18nService.Instance.Translate("推理引擎设置"),
            Content = new HardwareAccelerationView(viewModel),
            // 引擎卡片一行两张（卡片 300 + 间距 12），额外留出一些横向空间，避免卡片内容显得拥挤。
            Width = 1000,
            Height = 800,
            MinWidth = 760,
            MinHeight = 650,
            Owner = Application.Current.MainWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ExtendsContentIntoTitleBar = true,
            WindowBackdropType = WindowBackdropType.Auto,
        };
        dialogWindow.SourceInitialized += (s, e) => WindowHelper.TryApplySystemBackdrop(dialogWindow);
        var closing = false;
        dialogWindow.Closing += async (_, args) =>
        {
            if (!viewModel.IsBusy) return;
            args.Cancel = true;
            if (closing) return;
            closing = true;
            await viewModel.StopAsync();
            dialogWindow.Close();
        };
        dialogWindow.Closed += (_, _) => viewModel.Dispose();
        var result = dialogWindow.ShowDialog();
    }

    public string InferenceRuntimeStatusText
    {
        get
        {
            var text = _inferenceRuntime.IsReady ? _inferenceRuntime.Current.Description : "推理初始化中";
            return _inferenceRuntime.HasPendingRestart
                ? text + "（设置已保存，待重启验证）" : text;
        }
    }

    private void OnInferenceSettingsChanged(object? sender, EventArgs e)
        => UIDispatcherHelper.BeginInvoke(() =>
        {
            if (!_disposed) OnPropertyChanged(nameof(InferenceRuntimeStatusText));
        });
}
