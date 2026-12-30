using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace BetterGenshinImpact.ViewModel.Windows;

/// <param name="Mode">显示模式</param>
/// <param name="Title">名称</param>
/// <param name="Description">说明</param>
/// <param name="Argument">对应的启动参数，仅用于展示</param>
public sealed record GenshinDisplayModeOption(GenshinDisplayMode Mode, string Title, string Description, string Argument)
{
    public bool HasArgument => !string.IsNullOrEmpty(Argument);
}

public enum GenshinResolutionKind
{
    /// <summary>
    /// 不指定
    /// </summary>
    None,

    /// <summary>
    /// 列表中的固定分辨率
    /// </summary>
    Fixed,

    /// <summary>
    /// 自定义
    /// </summary>
    Custom
}

public sealed record GenshinResolutionOption(GenshinResolutionKind Kind, int Width, int Height, string Title, string Hint)
{
    public bool HasHint => !string.IsNullOrEmpty(Hint);
}

/// <param name="Index">从 1 开始的显示器序号，null 表示不指定</param>
public sealed record GenshinMonitorOption(int? Index, string Title);

/// <summary>
/// 启动参数设置窗口。界面选项与最终参数字符串双向同步：改选项会重新拼接参数，手动编辑参数会反解析到选项上
/// </summary>
public partial class GenshinStartArgsViewModel : ViewModel
{
    public const string PresetBorderless1080 = "Borderless1080";
    public const string PresetWindowed1080 = "Windowed1080";
    public const string PresetBorderlessNative = "BorderlessNative";

    private const int RecommendedWidth = 1920;
    private const int RecommendedHeight = 1080;

    private readonly GenshinStartConfig _config;
    private readonly IReadOnlyList<DisplayMonitorInfo> _monitors;
    private readonly ObservableCollection<GenshinMonitorOption> _monitorOptions;

    /// <summary>
    /// 正在把一侧的变化同步到另一侧，期间忽略属性变化回调
    /// </summary>
    private bool _syncing;

    /// <summary>
    /// 请求关闭窗口，参数表示是否保存
    /// </summary>
    public event Action<bool>? RequestClose;

    public IReadOnlyList<GenshinDisplayModeOption> DisplayModes { get; }

    public IReadOnlyList<GenshinResolutionOption> Resolutions { get; }

    public ObservableCollection<GenshinMonitorOption> Monitors => _monitorOptions;

    [ObservableProperty]
    private GenshinDisplayModeOption _selectedDisplayMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomResolution))]
    private GenshinResolutionOption _selectedResolution;

    [ObservableProperty]
    private double? _customWidth;

    [ObservableProperty]
    private double? _customHeight;

    [ObservableProperty]
    private GenshinMonitorOption _selectedMonitor;

    [ObservableProperty]
    private string _extraArguments = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasArguments))]
    private string _finalArguments = string.Empty;

    /// <summary>
    /// 允许手动编辑最终参数，默认关闭
    /// </summary>
    [ObservableProperty]
    private bool _isManualEditEnabled;

    [ObservableProperty]
    private bool _restoreDisplaySettingsAfterLaunch;

    public bool IsCustomResolution => SelectedResolution.Kind == GenshinResolutionKind.Custom;

    public bool HasArguments => !string.IsNullOrWhiteSpace(FinalArguments);

    /// <summary>在桌面分身里启动：窗口大小固定，不使用这里的显示设置</summary>
    public bool IsDesktop { get; }

    /// <summary>
    /// 当前分辨率无边框窗口预设使用的分辨率说明
    /// </summary>
    public string NativeResolutionText
    {
        get
        {
            var monitor = GetTargetMonitor();
            return $"{monitor.Width} × {monitor.Height}";
        }
    }

    public bool IsPresetBorderless1080Active => IsPresetActive(PresetBorderless1080);

    public bool IsPresetWindowed1080Active => IsPresetActive(PresetWindowed1080);

    public bool IsPresetBorderlessNativeActive => IsPresetActive(PresetBorderlessNative);

    /// <summary>
    /// 显示器的宽或高与 1080P 一致时，1080P 无边框窗口正好铺满一个方向，推荐它；否则屏幕更大，推荐 1080P 窗口
    /// </summary>
    public bool IsPresetBorderless1080Recommended
    {
        get
        {
            var monitor = GetTargetMonitor();
            return monitor.Width == RecommendedWidth || monitor.Height == RecommendedHeight;
        }
    }

    public bool IsPresetWindowed1080Recommended => !IsPresetBorderless1080Recommended;

    /// <summary>
    /// 分辨率相关的提醒，为空时不显示
    /// </summary>
    public string ResolutionWarning { get; private set; } = string.Empty;

    public bool HasResolutionWarning => !string.IsNullOrEmpty(ResolutionWarning);

    /// <summary>
    /// 提醒对应的一键修正按钮文案
    /// </summary>
    public string ResolutionFixText { get; private set; } = string.Empty;

    /// <summary>
    /// 一键修正要应用的显示模式和分辨率
    /// </summary>
    private (GenshinDisplayMode Mode, int Width, int Height)? _resolutionFix;

    /// <summary>
    /// 16:9 分辨率，从大到小，用于修正非 16:9 的分辨率
    /// </summary>
    private static readonly (int Width, int Height)[] Standard16By9Resolutions =
        [(3840, 2160), (2560, 1440), (1920, 1080), (1600, 900), (1280, 720)];

    /// <param name="config">账号的启动参数设置</param>
    /// <param name="isDesktop">是否在桌面分身里启动</param>
    public GenshinStartArgsViewModel(GenshinStartConfig config, bool isDesktop)
    {
        _config = config;
        _monitors = DisplayMonitorHelper.GetMonitors();
        IsDesktop = isDesktop;

        DisplayModes = CreateDisplayModes();
        Resolutions = CreateResolutions(_monitors.First(m => m.IsPrimary || m.Index == 1));
        _monitorOptions = CreateMonitorOptions(_monitors);

        _selectedDisplayMode = DisplayModes[0];
        _selectedResolution = Resolutions[0];
        _selectedMonitor = _monitorOptions[0];
        _restoreDisplaySettingsAfterLaunch = config.RestoreDisplaySettingsAfterLaunch;

        _syncing = true;
        FinalArguments = config.GenshinStartArgs?.Trim() ?? string.Empty;
        _syncing = false;
        LoadOptions(FinalArguments);
    }

    /// <summary>
    /// 首页展示用的启动参数摘要
    /// </summary>
    public static string GetSummary(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return I18nService.Instance.Translate("未设置，沿用游戏内的显示设置");
        }

        var options = GenshinStartArguments.Parse(arguments);
        var parts = new List<string>();
        var mode = CreateDisplayModes().FirstOrDefault(m => m.Mode == options.DisplayMode && m.Mode != GenshinDisplayMode.Default);
        if (mode != null)
        {
            parts.Add(mode.Title);
        }

        if (options.Width != null || options.Height != null)
        {
            parts.Add($"{options.Width?.ToString() ?? "?"} × {options.Height?.ToString() ?? "?"}");
        }

        if (options.Monitor != null)
        {
            parts.Add(string.Format(I18nService.Instance.Translate("显示器 {0}"), options.Monitor));
        }

        if (!string.IsNullOrWhiteSpace(options.ExtraArguments))
        {
            parts.Add(I18nService.Instance.Translate("其他参数"));
        }

        return string.Join(" · ", parts);
    }

    partial void OnSelectedDisplayModeChanged(GenshinDisplayModeOption value) => OnOptionsChanged();

    partial void OnSelectedResolutionChanged(GenshinResolutionOption value)
    {
        if (!_syncing && value.Kind == GenshinResolutionKind.Custom && CustomWidth == null && CustomHeight == null)
        {
            // 切到自定义时，用当前屏幕分辨率作为初始值，方便在此基础上修改
            var monitor = GetTargetMonitor();
            _syncing = true;
            CustomWidth = monitor.Width;
            CustomHeight = monitor.Height;
            _syncing = false;
        }

        OnOptionsChanged();
    }

    partial void OnCustomWidthChanged(double? value) => OnOptionsChanged();

    partial void OnCustomHeightChanged(double? value) => OnOptionsChanged();

    partial void OnSelectedMonitorChanged(GenshinMonitorOption value)
    {
        OnPropertyChanged(nameof(NativeResolutionText));
        OnPropertyChanged(nameof(IsPresetBorderless1080Recommended));
        OnPropertyChanged(nameof(IsPresetWindowed1080Recommended));
        OnOptionsChanged();
    }

    partial void OnExtraArgumentsChanged(string value) => OnOptionsChanged();

    partial void OnFinalArgumentsChanged(string value)
    {
        if (_syncing)
        {
            return;
        }

        // 手动编辑最终参数：反解析到界面选项上，不回写文本，避免打字时光标跳动
        LoadOptions(value);
    }

    [RelayCommand]
    private void ApplyPreset(string? preset)
    {
        var (mode, width, height) = GetPreset(preset);
        if (mode == null)
        {
            return;
        }

        _syncing = true;
        SelectedDisplayMode = DisplayModes.First(m => m.Mode == mode);
        SetResolution(width, height);
        _syncing = false;
        OnOptionsChanged();
    }

    /// <summary>
    /// 按分辨率提醒给出的方案修正
    /// </summary>
    [RelayCommand]
    private void FixResolution()
    {
        if (_resolutionFix is not { } fix)
        {
            return;
        }

        var (mode, width, height) = fix;

        _syncing = true;
        SelectedDisplayMode = DisplayModes.First(m => m.Mode == mode);
        SetResolution(width, height);
        _syncing = false;
        OnOptionsChanged();
    }

    [RelayCommand]
    private void Reset()
    {
        _syncing = true;
        SelectedDisplayMode = DisplayModes[0];
        SelectedResolution = Resolutions[0];
        CustomWidth = null;
        CustomHeight = null;
        SelectedMonitor = _monitorOptions[0];
        ExtraArguments = string.Empty;
        _syncing = false;
        OnOptionsChanged();
    }

    [RelayCommand]
    private void Save()
    {
        _config.GenshinStartArgs = FinalArguments.Trim();
        _config.RestoreDisplaySettingsAfterLaunch = RestoreDisplaySettingsAfterLaunch;
        RequestClose?.Invoke(true);
    }

    [RelayCommand]
    private void Cancel()
    {
        RequestClose?.Invoke(false);
    }

    /// <summary>
    /// 界面选项变化：重新拼接最终参数
    /// </summary>
    private void OnOptionsChanged()
    {
        if (_syncing)
        {
            return;
        }

        _syncing = true;
        FinalArguments = GenshinStartArguments.Build(CurrentOptions());
        _syncing = false;
        RefreshDerivedState();
    }

    /// <summary>
    /// 把参数字符串解析到界面选项上
    /// </summary>
    private void LoadOptions(string arguments)
    {
        var options = GenshinStartArguments.Parse(arguments);
        _syncing = true;
        SelectedDisplayMode = DisplayModes.First(m => m.Mode == options.DisplayMode);
        SetResolution(options.Width, options.Height);
        SelectedMonitor = GetOrAddMonitorOption(options.Monitor);
        ExtraArguments = options.ExtraArguments;
        _syncing = false;
        RefreshDerivedState();
    }

    private GenshinStartOptions CurrentOptions()
    {
        var (width, height) = GetEffectiveResolution();
        return new GenshinStartOptions
        {
            DisplayMode = SelectedDisplayMode.Mode,
            Width = width,
            Height = height,
            Monitor = SelectedMonitor.Index,
            ExtraArguments = ExtraArguments
        };
    }

    private (int? Width, int? Height) GetEffectiveResolution()
    {
        return SelectedResolution.Kind switch
        {
            GenshinResolutionKind.Fixed => (SelectedResolution.Width, SelectedResolution.Height),
            GenshinResolutionKind.Custom => (ToPositiveInt(CustomWidth), ToPositiveInt(CustomHeight)),
            _ => (null, null)
        };
    }

    private static int? ToPositiveInt(double? value)
    {
        return value is >= 1 and <= 100000 ? (int)Math.Round(value.Value) : null;
    }

    private void SetResolution(int? width, int? height)
    {
        if (width == null && height == null)
        {
            SelectedResolution = Resolutions[0];
            return;
        }

        var match = Resolutions.FirstOrDefault(r => r.Kind == GenshinResolutionKind.Fixed && r.Width == width && r.Height == height);
        if (match != null)
        {
            SelectedResolution = match;
            return;
        }

        SelectedResolution = Resolutions.First(r => r.Kind == GenshinResolutionKind.Custom);
        CustomWidth = width;
        CustomHeight = height;
    }

    private GenshinMonitorOption GetOrAddMonitorOption(int? index)
    {
        if (index == null)
        {
            return _monitorOptions[0];
        }

        var option = _monitorOptions.FirstOrDefault(m => m.Index == index);
        if (option != null)
        {
            return option;
        }

        // 参数里指定了当前没有连接的显示器，保留该选项，避免打开窗口就把参数改掉
        option = new GenshinMonitorOption(index, string.Format(I18nService.Instance.Translate("显示器 {0}（未连接）"), index));
        _monitorOptions.Add(option);
        return option;
    }

    private DisplayMonitorInfo GetTargetMonitor()
    {
        return _monitors.FirstOrDefault(m => m.Index == SelectedMonitor?.Index)
               ?? _monitors.First(m => m.IsPrimary || m.Index == 1);
    }

    private (GenshinDisplayMode? Mode, int Width, int Height) GetPreset(string? preset)
    {
        var monitor = GetTargetMonitor();
        return preset switch
        {
            PresetBorderless1080 => (GenshinDisplayMode.Borderless, RecommendedWidth, RecommendedHeight),
            PresetWindowed1080 => (GenshinDisplayMode.Windowed, RecommendedWidth, RecommendedHeight),
            PresetBorderlessNative => (GenshinDisplayMode.Borderless, monitor.Width, monitor.Height),
            _ => (null, 0, 0)
        };
    }

    private bool IsPresetActive(string preset)
    {
        var (mode, width, height) = GetPreset(preset);
        var (currentWidth, currentHeight) = GetEffectiveResolution();
        return SelectedDisplayMode.Mode == mode && currentWidth == width && currentHeight == height;
    }

    private void RefreshDerivedState()
    {
        (ResolutionWarning, ResolutionFixText, _resolutionFix) = EvaluateResolution();
        OnPropertyChanged(nameof(ResolutionWarning));
        OnPropertyChanged(nameof(HasResolutionWarning));
        OnPropertyChanged(nameof(ResolutionFixText));
        OnPropertyChanged(nameof(IsPresetBorderless1080Active));
        OnPropertyChanged(nameof(IsPresetWindowed1080Active));
        OnPropertyChanged(nameof(IsPresetBorderlessNativeActive));
    }

    /// <summary>
    /// 检查当前显示模式与分辨率，返回提醒、修正按钮文案和修正方案
    /// </summary>
    private (string Warning, string FixText, (GenshinDisplayMode Mode, int Width, int Height)? Fix) EvaluateResolution()
    {
        var (width, height) = GetEffectiveResolution();
        if (width == null || height == null)
        {
            return (string.Empty, string.Empty, null);
        }

        var monitor = GetTargetMonitor();
        var mode = SelectedDisplayMode.Mode;
        if (mode == GenshinDisplayMode.Windowed && (width >= monitor.Width || height >= monitor.Height))
        {
            // 改成无边框后若仍超出屏幕，会继续提示“改为屏幕分辨率”
            return (I18nService.Instance.Translate("窗口模式的分辨率不小于屏幕分辨率时，标题栏会让窗口超出屏幕，建议改用无边框窗口或更小的分辨率。"),
                I18nService.Instance.Translate("改用无边框窗口"),
                (GenshinDisplayMode.Borderless, width.Value, height.Value));
        }

        if (width > monitor.Width || height > monitor.Height)
        {
            return (I18nService.Instance.Translate("分辨率超过了显示器的分辨率，游戏画面可能显示不完整。"),
                FormatChangeTo(monitor.Width, monitor.Height),
                (mode, monitor.Width, monitor.Height));
        }

        if (Math.Abs((double)width.Value / height.Value - 16d / 9d) > 0.01)
        {
            // 选能放进屏幕的最大 16:9 分辨率；窗口模式要给标题栏留出空间
            var (fixWidth, fixHeight) = Standard16By9Resolutions.FirstOrDefault(r => mode == GenshinDisplayMode.Windowed
                ? r.Width < monitor.Width && r.Height < monitor.Height
                : r.Width <= monitor.Width && r.Height <= monitor.Height);
            if (fixWidth == 0)
            {
                (fixWidth, fixHeight) = Standard16By9Resolutions[^1];
            }

            return (I18nService.Instance.Translate("BetterGI 的识别基于 16:9 画面，非 16:9 分辨率可能导致部分功能识别异常。"),
                FormatChangeTo(fixWidth, fixHeight),
                (mode, fixWidth, fixHeight));
        }

        return (string.Empty, string.Empty, null);
    }

    private static string FormatChangeTo(int width, int height)
    {
        return string.Format(I18nService.Instance.Translate("改为 {0}"), $"{width} × {height}");
    }

    private static List<GenshinDisplayModeOption> CreateDisplayModes()
    {
        return
        [
            new(GenshinDisplayMode.Default,
                I18nService.Instance.Translate("不指定"),
                I18nService.Instance.Translate("沿用游戏内的显示模式设置"),
                string.Empty),
            new(GenshinDisplayMode.Borderless,
                I18nService.Instance.Translate("无边框窗口"),
                I18nService.Instance.Translate("没有标题栏和边框的窗口。分辨率与屏幕一致时看起来和全屏一样，切换窗口更流畅"),
                $"{GenshinStartArguments.PopupWindow} {GenshinStartArguments.ScreenFullscreen} 0"),
            new(GenshinDisplayMode.Windowed,
                I18nService.Instance.Translate("窗口"),
                I18nService.Instance.Translate("带标题栏的普通窗口，可以拖动位置，适合挂机时同时使用电脑"),
                $"{GenshinStartArguments.ScreenFullscreen} 0"),
            new(GenshinDisplayMode.Fullscreen,
                I18nService.Instance.Translate("全屏"),
                I18nService.Instance.Translate("游戏画面铺满整个屏幕"),
                $"{GenshinStartArguments.ScreenFullscreen} 1"),
            new(GenshinDisplayMode.ExclusiveFullscreen,
                I18nService.Instance.Translate("独占全屏"),
                I18nService.Instance.Translate("游戏独占显示输出。与游戏内浏览器不兼容，切出游戏较慢，不了解请不要选择"),
                $"{GenshinStartArguments.WindowMode} exclusive {GenshinStartArguments.ScreenFullscreen} 1")
        ];
    }

    private static List<GenshinResolutionOption> CreateResolutions(DisplayMonitorInfo primary)
    {
        var recommended = I18nService.Instance.Translate("推荐");
        var fixedList = new List<(int Width, int Height, string Hint)>
        {
            (1280, 720, "720P"),
            (1600, 900, string.Empty),
            (1920, 1080, $"1080P · {recommended}"),
            (2560, 1440, "2K"),
            (3840, 2160, "4K"),
            (1920, 1200, "16:10"),
            (2560, 1600, "16:10"),
            (2560, 1080, "21:9"),
            (3440, 1440, "21:9"),
        };

        var currentScreen = I18nService.Instance.Translate("当前屏幕");
        var index = fixedList.FindIndex(r => r.Width == primary.Width && r.Height == primary.Height);
        if (index >= 0)
        {
            var item = fixedList[index];
            fixedList[index] = item with { Hint = string.IsNullOrEmpty(item.Hint) ? currentScreen : $"{item.Hint} · {currentScreen}" };
        }
        else
        {
            fixedList.Add((primary.Width, primary.Height, currentScreen));
        }

        var result = new List<GenshinResolutionOption>
        {
            new(GenshinResolutionKind.None, 0, 0, I18nService.Instance.Translate("不指定"),
                I18nService.Instance.Translate("沿用游戏内设置"))
        };
        result.AddRange(fixedList.Select(r => new GenshinResolutionOption(GenshinResolutionKind.Fixed, r.Width, r.Height,
            $"{r.Width} × {r.Height}", r.Hint)));
        result.Add(new GenshinResolutionOption(GenshinResolutionKind.Custom, 0, 0, I18nService.Instance.Translate("自定义"),
            I18nService.Instance.Translate("手动输入宽高")));
        return result;
    }

    private static ObservableCollection<GenshinMonitorOption> CreateMonitorOptions(IReadOnlyList<DisplayMonitorInfo> monitors)
    {
        var result = new ObservableCollection<GenshinMonitorOption>
        {
            new(null, I18nService.Instance.Translate("不指定（沿用游戏上次所在的显示器）"))
        };

        foreach (var monitor in monitors)
        {
            var title = string.Format(I18nService.Instance.Translate("显示器 {0}"), monitor.Index);
            if (monitor.IsPrimary)
            {
                title += I18nService.Instance.Translate("（主显示器）");
            }

            result.Add(new GenshinMonitorOption(monitor.Index, $"{title} · {monitor.Width} × {monitor.Height}"));
        }

        return result;
    }
}
