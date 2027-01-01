using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.Runtime.Win32;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.Service.Logging;
using BetterGenshinImpact.View.Windows;
using BetterGenshinImpact.ViewModel.Games;
using BetterGenshinImpact.ViewModel.Pages.Agent;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using BetterGenshinImpact.ViewModel.Pages.View;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fischless.GameCapture;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace BetterGenshinImpact.ViewModel.Pages;

/// <summary>
/// 启动页：当前账号的游戏状态和画面、“在哪里玩”，以及所选地方的设置，见 Docs/design/account-first.md 第 1 节。
/// 启动设置在 HomePageViewModel.Settings.cs，背景图片在 HomePageViewModel.Banner.cs。
/// </summary>
public partial class HomePageViewModel : ViewModel, IDisposable
{
    /// <summary>
    /// 页面显示期间更新画面和已用时间的间隔。
    /// </summary>
    private static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(1);

    private bool _disposed;

    public AllConfig Config { get; set; }

    private readonly ILogger<HomePageViewModel> _logger = App.GetLogger<HomePageViewModel>();

    /// <summary>
    /// 各账号的游戏。
    /// </summary>
    private readonly AccountGameActions _games;

    /// <summary>
    /// 当前账号的“在哪里玩”。
    /// </summary>
    private readonly IPuloniaAccountService _accounts;

    /// <summary>
    /// 合并游戏状态和账号的变化，在 UI 线程上依次刷新。
    /// </summary>
    private readonly PuloniaCoalescedRefresh _refresh;

    /// <summary>
    /// 页面显示期间更新画面和已用时间。
    /// </summary>
    private readonly DispatcherTimer _statusTimer;

    /// <summary>
    /// 当前账号的游戏状态。
    /// </summary>
    [ObservableProperty] private GameStatusView _status = GameStatusView.Create(null, GamePlace.Local);

    /// <summary>
    /// 状态旁的按钮。内容没有变化时保持同一份，避免按钮在点击途中被重新创建。
    /// </summary>
    [ObservableProperty] private IReadOnlyList<GameActionItem> _actions = [];

    /// <summary>
    /// 当前账号在桌面分身或网页版云原神中的游戏画面；在本机玩时没有。
    /// </summary>
    public GamePreviewViewModel Preview { get; }

    /// <summary>
    /// 当前账号在桌面分身或网页版云原神中的日志；在本机玩时没有，游戏上的遮罩已经能看到。
    /// </summary>
    public GameLogViewModel GameLog { get; }

    /// <summary>
    /// 当前账号所选的地方。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLocal))]
    [NotifyPropertyChangedFor(nameof(IsDesktop))]
    [NotifyPropertyChangedFor(nameof(IsCloud))]
    [NotifyPropertyChangedFor(nameof(PlaceSettingsTitle))]
    private GamePlace _place;

    /// <summary>
    /// 改变“在哪里玩”以后，游戏还开在原来的地方时的说明；没有时为空。
    /// </summary>
    [ObservableProperty] private string _placeHint = "";

    /// <summary>
    /// “在哪里玩”的三个选项。
    /// </summary>
    public IReadOnlyList<GamePlaceOption> Places { get; } =
        [new(GamePlace.Local), new(GamePlace.Desktop), new(GamePlace.Cloud)];

    /// <summary>是否在本机玩。</summary>
    public bool IsLocal => Place == GamePlace.Local;

    /// <summary>是否在桌面分身玩。</summary>
    public bool IsDesktop => Place == GamePlace.Desktop;

    /// <summary>是否在网页版云原神玩。</summary>
    public bool IsCloud => Place == GamePlace.Cloud;

    /// <summary>所选地方的设置标题，例如“本机设置”。</summary>
    public string PlaceSettingsTitle => string.Format(T("{0}设置"), GamePlaceText.GetName(Place));

    /// <summary>
    /// 创建启动页，订阅游戏状态和账号变化。
    /// </summary>
    public HomePageViewModel(
        IConfigService configService,
        AccountGameActions games,
        IPuloniaAccountService accounts,
        GameRuntimeService gameRuntimeService,
        Win32RuntimeProvider win32RuntimeProvider,
        ChildSessionService childSessionService,
        IBannerImageService bannerImageService,
        InferenceRuntimeService inferenceRuntime,
        HardwareAccelerationViewModelFactory hardwareAccelerationFactory,
        LogHub logHub,
        AgentSidePanelViewModel agent)
    {
        _games = games;
        _accounts = accounts;
        _inferenceRuntime = inferenceRuntime;
        _hardwareAccelerationFactory = hardwareAccelerationFactory;
        _gameRuntimeService = gameRuntimeService;
        _win32RuntimeProvider = win32RuntimeProvider;
        _childSessionService = childSessionService;
        _bannerImageService = bannerImageService;
        Preview = new GamePreviewViewModel(games, childSessionService, _logger);
        Config = configService.Get();
        GameLog = new GameLogViewModel(logHub, Config.CommonConfig, agent.AskAsync);
        _appliedCaptureModes = (Config.CaptureMode, Config.CloudWebCaptureMode);
        RefreshGenshinStartArgsSummary();
        ReadGameInstallPath();
        _inferenceRuntime.SettingsChanged += OnInferenceSettingsChanged;
        InitializeBannerImage();

        // WindowsGraphicsCapture 只支持 Win10 18362 及以上的版本 (Windows 10 version 1903 or later)
        // https://github.com/babalae/better-genshin-impact/issues/394
        if (!OsVersionHelper.IsWindows10_1903_OrGreater)
        {
            // 删除 _modeNames 中的 CaptureModes.WindowsGraphicsCapture / WindowsGraphicsCaptureV2
            // （V2 帧池用 CreateFreeThreaded，同样要求 1903+）
            _modeNames = _modeNames
                .Where(x => x.EnumName != CaptureModes.WindowsGraphicsCapture.ToString()
                         && x.EnumName != CaptureModes.WindowsGraphicsCaptureV2.ToString())
                .ToList();

            // DirectML 是在 Windows 10 版本 1903 和 Windows SDK 的相应版本中引入的。
            // https://learn.microsoft.com/zh-cn/windows/ai/directml/dml
            _inferenceDeviceTypes = _inferenceDeviceTypes
                .Where(x => x != InferenceDeviceType.DirectML)
                .ToArray();
        }

        _statusTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = StatusInterval };
        _statusTimer.Tick += OnStatusTick;
        _refresh = new PuloniaCoalescedRefresh(RefreshAsync, TimeSpan.FromMilliseconds(100));
        _games.Changed += _refresh.Request;
        _accounts.AccountsChanged += OnAccountsChanged;
        _accounts.CurrentAccountChanged += OnAccountsChanged;
        UpdateStatus();
        _refresh.Request();
    }

    /// <summary>
    /// 解除订阅，停止更新。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _statusTimer.Stop();
        Preview.Stop();
        GameLog.Stop();
        _games.Changed -= _refresh.Request;
        _accounts.AccountsChanged -= OnAccountsChanged;
        _accounts.CurrentAccountChanged -= OnAccountsChanged;
        _inferenceRuntime.SettingsChanged -= OnInferenceSettingsChanged;
        CancelBannerDownload();
        GC.SuppressFinalize(this);
    }

    [RelayCommand]
    private void OnLoaded()
    {
        _statusTimer.Start();
        Preview.Start();
        // 其他窗口可能清理过网页版云原神的缓存
        _measuredCloudAccountId = null;
        _refresh.Request();
    }

    /// <summary>
    /// 离开首页后停止更新画面和日志。
    /// </summary>
    [RelayCommand]
    private void OnUnloaded()
    {
        _statusTimer.Stop();
        Preview.Stop();
        GameLog.Stop();
    }

    /// <summary>
    /// 执行状态旁的按钮。打开游戏可能要等很久，期间仍能点“取消”。
    /// </summary>
    /// <param name="action">按钮</param>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ExecuteActionAsync(GameActionItem action) => _games.ExecuteAsync(_games.CurrentAccountId, action.Kind);

    /// <summary>
    /// 改变当前账号在哪里玩，下次启动时使用。
    /// </summary>
    /// <param name="option">选择的地方</param>
    [RelayCommand]
    private async Task SelectPlaceAsync(GamePlaceOption option)
    {
        if (option.Place == Place)
        {
            return;
        }

        try
        {
            await _accounts.SetPlaceAsync(_games.CurrentAccountId, option.Place);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _logger.LogWarning(exception, "保存“在哪里玩”失败");
            await ThemedMessageBox.WarningAsync(exception.Message, T("没有保存成功"));
        }
    }

    /// <summary>
    /// 账号的选择或设置变化，可能来自后台线程。
    /// </summary>
    private void OnAccountsChanged(object? sender, EventArgs e) => _refresh.Request();

    /// <summary>
    /// 重新读取当前账号在哪里玩，再更新状态。
    /// </summary>
    private async Task RefreshAsync()
    {
        var accountId = _games.CurrentAccountId;
        var account = (await _accounts.LoadAccountsAsync()).Accounts.FirstOrDefault(item => item.Id == accountId);
        if (account is null)
        {
            // 刚被删除，切换到其他账号后会再次刷新
            return;
        }

        Place = account.Place;
        foreach (var option in Places)
        {
            option.IsSelected = option.Place == Place;
        }

        UpdateStatus();
        await RefreshCloudDataAsync(accountId);
    }

    /// <summary>
    /// 更新状态文字、按钮，以及显示谁的画面和日志。
    /// </summary>
    private void UpdateStatus()
    {
        var game = _games.Find(_games.CurrentAccountId);
        Status = GameStatusView.Create(game, Place);
        if (!Actions.SequenceEqual(Status.Actions))
        {
            Actions = Status.Actions;
        }

        Preview.Refresh();
        if (_statusTimer.IsEnabled)
        {
            // 只在桌面分身或网页版云原神开着时显示，关闭后收起
            GameLog.Show(game is { IsOpen: true, Place: not GamePlace.Local } ? game : null);
        }

        PlaceHint = game is { IsOpen: true } && game.Place != Place
            ? string.Format(T("现在还在{0}玩，下次启动时改到{1}。"), GamePlaceText.GetName(game.Place), GamePlaceText.GetName(Place))
            : "";
    }

    /// <summary>
    /// 更新已用时间和画面。
    /// </summary>
    private void OnStatusTick(object? sender, EventArgs e)
    {
        UpdateStatus();
        _ = Preview.UpdateAsync();
    }

    /// <summary>
    /// 点击画面：显示游戏窗口。
    /// </summary>
    [RelayCommand]
    private Task ShowGameAsync() => _games.ExecuteAsync(_games.CurrentAccountId, GameActionKind.Show);

    /// <summary>翻译界面文字。</summary>
    private static string T(string text) => I18nService.Instance.Translate(text);
}
