using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Music.Model;
using BetterGenshinImpact.GameTask.Music.Service;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Helpers.DpiAwareness;
using BetterGenshinImpact.View.Controls;
using Vanara.PInvoke;

namespace BetterGenshinImpact.View;

/// <summary>
/// 练习模式的置顶覆盖窗口（灰白蓝极简风）。
///
/// 视觉与交互：
/// - 顶部去除外层大框与“自动对齐”诊断字样，所有提示统一使用圆角矩形（无椭圆形框）；
/// - 键位队列采用 1:1 正方形圆角矩形（单键 48x48）与 > 顺序箭头，兼容历史/预览平滑滑动与简谱/五线谱；
/// - 琴键上按前后顺序或和弦渐进显现：当前应按使用原引导圈向音符微幅内收（1.02 <-> 0.91），
///   并在琴键正中央叠加半透明圆形一闪一闪；
/// - 按键正确按下后，引导圈立即定格回 1:1 原始位置与尺寸固定保留不消失，直到切换下一段。
/// </summary>
public partial class MusicGuidedWindow : Window, IMusicGuidedOverlay
{
    /// <summary>原引导圈向内轻收 + 中心半透明圆一闪一闪的律动周期</summary>
    private static readonly TimeSpan PulsePeriod = TimeSpan.FromMilliseconds(1100);

    /// <summary>原引导圈向音符内收的上下倍率（幅度克制自然：1.02 <-> 0.91）</summary>
    private const double InwardMaxScale = 1.02d;
    private const double InwardMinScale = 0.91d;

    /// <summary>渐进显现入场动效时长</summary>
    private const double RevealDurationMs = 150d;

    /// <summary>按错时的红闪时间</summary>
    private static readonly TimeSpan ErrorFlashDuration = TimeSpan.FromMilliseconds(420);

    private const double BaseSlideDurationMs = 420d;
    private const double MinSlideDurationMs = 80d;

    /// <summary>现场微调的虚拟键码</summary>
    private const int VkControl = 0x11;
    private const int VkShift = 0x10;
    private const int VkReturn = 0x0D;
    private const int VkPrior = 0x21;
    private const int VkNext = 0x22;
    private const int VkLeft = 0x25;
    private const int VkUp = 0x26;
    private const int VkRight = 0x27;
    private const int VkDown = 0x28;
    private const int VkOemMinus = 0xBD;
    private const int VkOemPlus = 0xBB;
    private const int VkOemComma = 0xBC;
    private const int VkOemPeriod = 0xBE;
    private const int VkOem4 = 0xDB;
    private const int VkOem6 = 0xDD;
    private const int VkR = 0x52;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private static readonly nint HwndTopmost = new(-1);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    // ===== 灰白蓝极简主题冻结画刷（Tailwind Slate / White / Blue） =====
    private static readonly SolidColorBrush BluePrimaryBrush = Freeze(Color.FromRgb(0x25, 0x63, 0xEB));
    private static readonly SolidColorBrush BlueBrightBrush = Freeze(Color.FromRgb(0x3B, 0x82, 0xF6));
    private static readonly SolidColorBrush BlueSkyBrush = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush BlueSteelBrush = Freeze(Color.FromRgb(0x60, 0xA5, 0xFA));
    private static readonly SolidColorBrush BlueChordBrush = Freeze(Color.FromRgb(0x02, 0x84, 0xC7));
    private static readonly SolidColorBrush SlateDarkTextBrush = Freeze(Color.FromRgb(0x1E, 0x29, 0x3B));
    private static readonly SolidColorBrush SlateUpcomingRingBrush = Freeze(Color.FromArgb(0xA6, 0xCB, 0xD5, 0xE1));
    private static readonly SolidColorBrush RedErrorBrush = Freeze(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly SolidColorBrush RedErrorTextBrush = Freeze(Color.FromRgb(0xDC, 0x26, 0x26));

    /// <summary>引导圆弧底层深灰蓝描边，保证在米白琴键与明亮天空上同样锐利清晰</summary>
    private static readonly SolidColorBrush RingHaloBrush = Freeze(Color.FromArgb(0xCC, 0x0F, 0x17, 0x2A));

    /// <summary>琴键中心半透明闪烁圆形填充与描边</summary>
    private static readonly SolidColorBrush CenterBlinkFillBrush = Freeze(Color.FromRgb(0x60, 0xA5, 0xFA));
    private static readonly SolidColorBrush CenterBlinkStrokeBrush = Freeze(Color.FromArgb(0xCC, 0xF8, 0xFA, 0xFC));
    private static readonly SolidColorBrush CenterChordFillBrush = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));

    /// <summary>琴键 12 点钟 1:1 小圆角正方形徽标配色</summary>
    private static readonly SolidColorBrush BadgeActiveBgBrush = Freeze(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush BadgePinnedBgBrush = Freeze(Color.FromArgb(0xF0, 0xDB, 0xEA, 0xFE));
    private static readonly SolidColorBrush BadgeChordBgBrush = Freeze(Color.FromArgb(0xF2, 0xE0, 0xF2, 0xFE));
    private static readonly SolidColorBrush BadgeUpcomingBgBrush = Freeze(Color.FromArgb(0xD9, 0xF1, 0xF5, 0xF9));

    // ===== 顶部 1:1 正方形圆角矩形键帽配色（灰 / 白 / 蓝） =====
    private static readonly SolidColorBrush ChipActiveBgBrush = Freeze(Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush ChipActiveBorderBrush = Freeze(Color.FromRgb(0x25, 0x63, 0xEB));
    private static readonly SolidColorBrush ChipActiveTextBrush = Freeze(Color.FromRgb(0x1D, 0x4E, 0xD8));

    private static readonly SolidColorBrush ChipChordBgBrush = Freeze(Color.FromArgb(0xF5, 0xE0, 0xF2, 0xFE));
    private static readonly SolidColorBrush ChipChordBorderBrush = Freeze(Color.FromRgb(0x02, 0x84, 0xC7));
    private static readonly SolidColorBrush ChipChordTextBrush = Freeze(Color.FromRgb(0x03, 0x69, 0xA1));

    private static readonly SolidColorBrush ChipSatisfiedBgBrush = Freeze(Color.FromArgb(0xEB, 0xDB, 0xEA, 0xFE));
    private static readonly SolidColorBrush ChipSatisfiedBorderBrush = Freeze(Color.FromRgb(0x60, 0xA5, 0xFA));
    private static readonly SolidColorBrush ChipSatisfiedTextBrush = Freeze(Color.FromRgb(0x1E, 0x40, 0xAF));

    private static readonly SolidColorBrush ChipUpcomingBgBrush = Freeze(Color.FromArgb(0xD6, 0xF1, 0xF5, 0xF9));
    private static readonly SolidColorBrush ChipUpcomingBorderBrush = Freeze(Color.FromArgb(0xCC, 0xCB, 0xD5, 0xE1));
    private static readonly SolidColorBrush ChipUpcomingTextBrush = Freeze(Color.FromRgb(0x47, 0x55, 0x69));

    private static readonly SolidColorBrush ChipPreviewBgBrush = Freeze(Color.FromArgb(0xA6, 0xF1, 0xF5, 0xF9));
    private static readonly SolidColorBrush ChipPreviewBorderBrush = Freeze(Color.FromArgb(0x88, 0xCB, 0xD5, 0xE1));
    private static readonly SolidColorBrush ChipPreviewTextBrush = Freeze(Color.FromRgb(0x64, 0x74, 0x8B));

    private static readonly SolidColorBrush ChipErrorBgBrush = Freeze(Color.FromArgb(0xF2, 0xFE, 0xF2, 0xF2));
    private static readonly SolidColorBrush ChipErrorBorderBrush = Freeze(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly SolidColorBrush ChipErrorTextBrush = Freeze(Color.FromRgb(0xDC, 0x26, 0x26));

    private static readonly SolidColorBrush ArrowUpcomingBrush = Freeze(Color.FromRgb(0xE2, 0xE8, 0xF0));

    private static readonly Thickness ChipActiveBorderThickness = new(2.2);
    private static readonly Thickness ChipNormalBorderThickness = new(1.4);

    /// <summary>Lucide Check (ISC) 冻结路径</summary>
    private static readonly Geometry CheckGlyphGeometry = FreezeGeometry("M20 6L9 17l-5-5");

    private readonly Dictionary<char, KeyVisual> _keys = [];
    private readonly ObservableCollection<ChipVisual> _chips = [];
    private readonly TranslateTransform _chipsTransform = new();
    private readonly List<SlideTrack> _slideTracks = [];
    private int _slideVersion;
    private bool _isRendering;
    private readonly HashSet<int> _satisfiedGlobal = [];
    private readonly HashSet<int> _downKeys = [];
    private readonly DispatcherTimer _renderTimer;
    private readonly DispatcherTimer _followTimer;
    private DispatcherTimer? _toastTimer;
    private DispatcherTimer? _notationErrorTimer;

    private MusicGuidedPress[] _historyPresses = [];
    private MusicGuidedPress[] _segmentPresses = [];
    private MusicGuidedPress[] _previewPresses = [];
    private IReadOnlyList<MusicGuidedNotationNote> _notationNotes = [];
    private int _segmentFirstPressIndex;
    private int _totalPressCount;
    private bool _progressiveReveal = true;
    private bool _keepSatisfiedPinned = true;
    private bool _strictOrder = true;
    private int _activePressIndex = -1;
    private int _historySize;
    private int _visiblePreviewCount;
    private int _chipsStartPressIndex = -1;
    private int _chipsLoadedEndExclusive = -1;
    private int? _chipsLastMeasureIndex;
    private double _chipsFallbackEndX;
    private double _maxContentWidth = 960d;
    private EntryAnimation? _entryAnimation;
    private int _errorPressStart;
    private int _errorPressEndExclusive;
    private bool _hasSegment;
    private long _slideStartedAt;
    private double _slideDurationMs = 1d;
    private long _lastCompletedPressAt;
    private double _lastPressSlideDurationMs = BaseSlideDurationMs;
    private nint _gameHandle;
    private double _dpiScaleX = 1;
    private double _dpiScaleY = 1;
    private long _pulseStart;
    private bool _escapeHeld;
    private bool _calibrationOverlayVisible;
    private bool _isClosing;
    private bool _isPumping;
    private MusicGuidedSession? _session;

    private const int GameActiveCheckInterval = 250;
    private long _gameActiveCheckedAt;
    private bool _gameActiveCached;

    public MusicGuidedWindow()
    {
        InitializeComponent();

        DpiAwarenessExtension.InitializeDpiAwareness(this);
        KeyChips.ItemsSource = _chips;
        KeyChips.RenderTransform = _chipsTransform;

        _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _renderTimer.Tick += (_, _) => RenderFrame();

        _followTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _followTimer.Tick += (_, _) => FollowGameWindow();

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Geometry FreezeGeometry(string pathData)
    {
        var geo = Geometry.Parse(pathData);
        geo.Freeze();
        return geo;
    }

    public event Action? ExitRequested;

    public MusicGuidedSession? Session
    {
        get => _session;
        set => _session = value;
    }

    public MusicGuidedKeyLayoutConfig? KeyLayout { get; set; }

    public MusicNotationMode NotationMode { get; set; } = MusicNotationMode.None;

    public IReadOnlyDictionary<char, int> KeyMidiNotes { get; set; } = new Dictionary<char, int>();

    public bool IsAttached => _gameHandle != 0 && !_isClosing;

    public (double Width, double Height) CanvasSize
        => (Math.Max(1, OverlayCanvas.ActualWidth), Math.Max(1, OverlayCanvas.ActualHeight));

    private double LayoutScale
    {
        get
        {
            var height = OverlayCanvas.ActualHeight;
            return height > 1 ? height / MusicKeyLayout.ReferenceHeight : 1;
        }
    }

    public bool Attach(nint gameHandle)
    {
        if (gameHandle == 0)
        {
            return false;
        }

        _gameHandle = gameHandle;

        if (!IsVisible)
        {
            Show();
        }

        UpdateBounds();
        SetClickThrough(true);

        FitStatusPanel();
        _renderTimer.Start();
        _followTimer.Start();
        return true;
    }

    private void OnUiThread(Action action)
    {
        if (_isClosing)
        {
            return;
        }

        var dispatcher = Dispatcher;
        if (dispatcher == null)
        {
            action();
            return;
        }

        dispatcher.BeginInvoke(action);
    }

    public void UpdateDetach()
    {
        OnUiThread(UpdateDetachCore);
    }

    private void UpdateDetachCore()
    {
        _renderTimer.Stop();
        _followTimer.Stop();
        _notationErrorTimer?.Stop();
        _toastTimer?.Stop();
        _errorPressStart = 0;
        _errorPressEndExclusive = 0;
        StopSlideAnimation();
        FinishEntryAnimation();
        ClearRings();
        _chips.Clear();
        _chipsTransform.X = 0;
        NotationView.Clear();
        NotationView.ScrollOffsetX = 0;
        NotationView.Visibility = Visibility.Collapsed;
        NotationHost.Visibility = Visibility.Collapsed;
        _historyPresses = [];
        _previewPresses = [];
        _notationNotes = [];
        _historySize = 0;
        _visiblePreviewCount = 0;
        _chipsStartPressIndex = -1;
        _chipsLoadedEndExclusive = -1;
        _chipsLastMeasureIndex = null;
        _chipsFallbackEndX = 0d;
        _lastCompletedPressAt = 0;
        _lastPressSlideDurationMs = BaseSlideDurationMs;
        _satisfiedGlobal.Clear();
        _activePressIndex = -1;
        _hasSegment = false;
    }

    public void UpdateSegment(MusicGuidedSegmentUpdate update)
    {
        OnUiThread(() => UpdateSegmentCore(update));
    }

    private void UpdateSegmentCore(MusicGuidedSegmentUpdate update)
    {
        if (_isClosing)
        {
            return;
        }

        var newStart = update.FirstPressIndex - update.HistoryPresses.Count;
        var newEnd = update.FirstPressIndex
                     + update.Presses.Count
                     + Math.Max(0, update.VisiblePreviewCount);
        var canContinueStream = _hasSegment
                                && _chips.Count > 0
                                && newStart >= _chipsStartPressIndex
                                && newStart < _chipsLoadedEndExclusive;
        var isFirstLoad = !canContinueStream;

        StopSlideAnimation();
        FinishEntryAnimation();

        _segmentFirstPressIndex = update.FirstPressIndex;
        _totalPressCount = Math.Max(update.TotalPressCount, update.FirstPressIndex + update.Presses.Count);
        _progressiveReveal = update.ProgressiveReveal;
        _keepSatisfiedPinned = update.KeepSatisfiedPinned;
        _strictOrder = update.StrictOrder;
        _segmentPresses = update.Presses.ToArray();
        _historyPresses = update.HistoryPresses.ToArray();
        _previewPresses = update.PreviewPresses.ToArray();
        _notationNotes = update.NotationNotes;
        _historySize = Math.Max(0, update.HistorySize);
        _visiblePreviewCount = Math.Max(0, update.VisiblePreviewCount);
        _notationErrorTimer?.Stop();
        _errorPressStart = 0;
        _errorPressEndExclusive = 0;
        _satisfiedGlobal.Clear();
        _activePressIndex = -1;
        _hasSegment = true;

        RebuildRings(update.Positions);
        _pulseStart = Environment.TickCount64;

        var missing = new List<char>();
        foreach (var key in _segmentPresses.SelectMany(p => p.Keys).Distinct())
        {
            if (!update.Positions.ContainsKey(key))
            {
                missing.Add(key);
            }
        }

        TrackText.Text = string.IsNullOrWhiteSpace(update.TrackName) ? "练习模式" : update.TrackName;
        SegmentText.Text = update.Total <= 0 ? "练习中" : $"{update.Index + 1} / {update.Total}";

        if (missing.Count == 0)
        {
            UnmappedText.Text = string.Empty;
            UnmappedBanner.Visibility = Visibility.Collapsed;
        }
        else
        {
            UnmappedText.Text = $"当前乐器缺少键位：{string.Join("  ", missing)}";
            UnmappedBanner.Visibility = Visibility.Visible;
        }

        var newChipEntries = new List<ChipVisual>();
        var fallbackEntryOffset = SyncChips(newStart, newEnd, isFirstLoad, newChipEntries);

        HideToast();
        ApplyProgress(update.SatisfiedPressIndices, [], animatePress: false);

        UpdateChipLayout();
        UpdateViewportSizing();
        ComputeScrollTarget(_satisfiedGlobal.Count, out var chipTarget, out var notationTarget);
        if (isFirstLoad)
        {
            _chipsTransform.X = chipTarget;
            NotationView.ScrollOffsetX = notationTarget;
            NotationView.NewNotesEntryOffsetX = 0d;
            foreach (var chip in newChipEntries)
            {
                chip.EntryTransform.X = 0d;
            }

            return;
        }

        var duration = ResolveTransitionDuration();
        StartSlideAnimation(chipTarget, notationTarget, duration);
        var notationEntryOffset = NotationMode != MusicNotationMode.None && _notationNotes.Count > 0
            ? NotationView.NewNotesEntryOffsetX
            : 0d;
        var entryOffset = NotationMode != MusicNotationMode.None && _notationNotes.Count > 0
            ? notationEntryOffset
            : fallbackEntryOffset;
        foreach (var chip in newChipEntries)
        {
            chip.EntryTransform.X = entryOffset;
        }

        StartEntryAnimation(newChipEntries, entryOffset, duration);
    }

    public void UpdateProgress(IReadOnlyList<int> satisfiedPressIndices, IReadOnlyList<char> heldKeys)
    {
        OnUiThread(() => ApplyProgress(satisfiedPressIndices, heldKeys, animatePress: true));
    }

    private void ApplyProgress(IReadOnlyList<int> satisfiedPressIndices, IReadOnlyList<char> heldKeys, bool animatePress = false)
    {
        if (_isClosing)
        {
            return;
        }

        var previousSatisfiedCount = _satisfiedGlobal.Count;
        var hadErrorFlash = _errorPressStart < _errorPressEndExclusive;
        _errorPressStart = 0;
        _errorPressEndExclusive = 0;
        _notationErrorTimer?.Stop();

        var satisfied = new HashSet<int>(satisfiedPressIndices);
        var held = heldKeys.Count == 0 ? null : new HashSet<char>(heldKeys);

        var activeLocal = -1;
        for (var i = 0; i < _segmentPresses.Length; i++)
        {
            if (!satisfied.Contains(i))
            {
                activeLocal = i;
                break;
            }
        }

        _activePressIndex = activeLocal >= 0 ? _segmentFirstPressIndex + activeLocal : -1;
        _satisfiedGlobal.Clear();
        foreach (var local in satisfied)
        {
            _satisfiedGlobal.Add(_segmentFirstPressIndex + local);
        }

        UpdateProgressPercent(satisfied.Count);

        var activePress = activeLocal >= 0 && activeLocal < _segmentPresses.Length
            ? _segmentPresses[activeLocal]
            : null;
        var activeKeys = activePress == null ? null : new HashSet<char>(activePress.Keys);
        var isCurrentChord = activePress != null && activePress.Keys.Length > 1;
        var hasActiveChordHeld = isCurrentChord && held != null && activeKeys != null && activeKeys.Any(held.Contains);

        // 1. 更新 1:1 圆角矩形键帽 + > 顺序箭头样式
        foreach (var chip in _chips)
        {
            if (chip.Kind != ChipKind.Press)
            {
                continue;
            }

            if (chip.IsHistory)
            {
                chip.ApplySatisfied();
                continue;
            }

            if (chip.IsPreview)
            {
                chip.ApplyPreview();
                continue;
            }

            if (satisfied.Contains(chip.LocalIndex))
            {
                chip.ApplySatisfied();
            }
            else if (chip.LocalIndex == activeLocal)
            {
                chip.ApplyActive(hasActiveChordHeld);
            }
            else if (!_progressiveReveal && !_strictOrder)
            {
                chip.ApplyActive(false);
            }
            else
            {
                chip.ApplyUpcoming();
            }
        }

        if (hadErrorFlash)
        {
            RestoreCurrentChipColors();
        }

        RefreshNotation();

        if (animatePress && _hasSegment)
        {
            var completedNow = satisfied.Count > previousSatisfiedCount;
            var regressed = satisfied.Count < previousSatisfiedCount;
            if (completedNow || regressed)
            {
                var now = Environment.TickCount64;
                double duration;
                if (completedNow)
                {
                    var interval = _lastCompletedPressAt > 0 ? now - _lastCompletedPressAt : long.MaxValue;
                    duration = ComputePressSlideDuration(interval);
                    _lastCompletedPressAt = now;
                    _lastPressSlideDurationMs = duration;
                }
                else
                {
                    _lastCompletedPressAt = 0;
                    duration = BaseSlideDurationMs;
                }

                ComputeScrollTarget(satisfied.Count, out var chipTarget, out var notationTarget);
                StartSlideAnimation(chipTarget, notationTarget, duration);
            }
        }

        // 2. 统计本段内已正确按过的键（用于已按 1:1 固定保留不消失）
        var satisfiedKeys = new HashSet<char>();
        foreach (var doneIndex in satisfied)
        {
            if (doneIndex >= 0 && doneIndex < _segmentPresses.Length)
            {
                foreach (var k in _segmentPresses[doneIndex].Keys)
                {
                    satisfiedKeys.Add(k);
                }
            }
        }

        // 3. 逐键更新琴键引导（渐进显现 / 原引导圈微幅内收 + 中心圆闪烁 / 已按 1:1 固定原位不消失）
        var tickNow = Environment.TickCount64;
        foreach (var visual in _keys.Values)
        {
            var key = visual.Key;

            if (activeKeys != null && activeKeys.Contains(key))
            {
                var stepNumber = activeLocal + 1;
                if (held != null && held.Contains(key))
                {
                    visual.SetChordPartial(stepNumber);
                }
                else
                {
                    visual.SetActive(stepNumber, isCurrentChord, tickNow);
                }

                continue;
            }

            if (!_progressiveReveal && !_strictOrder)
            {
                var unplayedOrder = FindCurrentOrder(key, satisfied);
                if (unplayedOrder >= 0)
                {
                    if (held != null && held.Contains(key))
                    {
                        visual.SetChordPartial(unplayedOrder + 1);
                    }
                    else
                    {
                        var chord = _segmentPresses[unplayedOrder].Keys.Length > 1;
                        visual.SetActive(unplayedOrder + 1, chord, tickNow);
                    }

                    continue;
                }
            }

            if (satisfiedKeys.Contains(key))
            {
                if (_keepSatisfiedPinned)
                {
                    visual.SetPinnedSatisfied();
                }
                else
                {
                    visual.SetHidden();
                }

                continue;
            }

            if (_progressiveReveal)
            {
                visual.SetHidden();
            }
            else
            {
                var upcomingOrder = FindCurrentOrder(key, satisfied);
                if (upcomingOrder >= 0)
                {
                    visual.SetUpcoming(upcomingOrder + 1);
                }
                else
                {
                    visual.SetHidden();
                }
            }
        }
    }

    private void UpdateProgressPercent(int satisfiedInSegment)
    {
        var total = Math.Max(1, _totalPressCount);
        var done = Math.Clamp(_segmentFirstPressIndex + satisfiedInSegment, 0, total);
        var ratio = done / (double)total;
        ProgressPercentText.Text = $"{(int)Math.Round(ratio * 100)}%";
    }

    public void UpdateError(string wrongKeys, string rollbackHint, int errorPressStart, int errorPressEndExclusive)
    {
        OnUiThread(() => UpdateErrorCore(wrongKeys, rollbackHint, errorPressStart, errorPressEndExclusive));
    }

    private void UpdateErrorCore(string wrongKeys, string rollbackHint, int errorPressStart, int errorPressEndExclusive)
    {
        if (_isClosing)
        {
            return;
        }

        _errorPressStart = errorPressStart;
        _errorPressEndExclusive = Math.Max(errorPressStart, errorPressEndExclusive);

        var action = string.IsNullOrEmpty(rollbackHint) ? "本段重新开始" : rollbackHint;
        ShowTransientToast(RedErrorBrush, RedErrorTextBrush, string.IsNullOrEmpty(wrongKeys)
            ? $"按错了，{action}"
            : $"按错 {wrongKeys}，{action}", 1800);

        if (_errorPressStart < _errorPressEndExclusive)
        {
            foreach (var chip in _chips)
            {
                if (chip.Kind != ChipKind.Press || chip.IsHistory)
                {
                    continue;
                }

                if (chip.GlobalIndex < _errorPressStart || chip.GlobalIndex >= _errorPressEndExclusive)
                {
                    continue;
                }

                chip.ApplyError();
            }
        }

        RefreshNotation();
        _notationErrorTimer ??= CreateNotationErrorTimer();
        _notationErrorTimer.Stop();
        _notationErrorTimer.Start();

        var now = Environment.TickCount64;
        foreach (var visual in _keys.Values)
        {
            if (visual.IsVisibleState && (_errorPressStart >= _errorPressEndExclusive || IsKeyInErrorPresses(visual.Key)))
            {
                visual.FlashError(now);
            }
        }
    }

    private bool IsKeyInErrorPresses(char key)
    {
        var localStart = Math.Max(0, _errorPressStart - _segmentFirstPressIndex);
        var localEnd = Math.Min(_segmentPresses.Length, _errorPressEndExclusive - _segmentFirstPressIndex);
        for (var i = localStart; i < localEnd; i++)
        {
            if (_segmentPresses[i].Keys.Contains(key))
            {
                return true;
            }
        }

        return false;
    }

    public void UpdateOrderHint(string expectedKeys)
    {
        OnUiThread(() => UpdateOrderHintCore(expectedKeys));
    }

    private void UpdateOrderHintCore(string expectedKeys)
    {
        if (_isClosing)
        {
            return;
        }

        ShowTransientToast(BlueChordBrush, SlateDarkTextBrush, string.IsNullOrEmpty(expectedKeys)
            ? "请按顺序弹奏当前高亮键"
            : $"请先按 {expectedKeys}", 1600);
    }

    public void UpdateCompleted(string trackName)
    {
        OnUiThread(() => UpdateCompletedCore(trackName));
    }

    private void UpdateCompletedCore(string trackName)
    {
        if (_isClosing)
        {
            return;
        }

        ProgressPercentText.Text = "100%";
        ShowToast(BluePrimaryBrush, BluePrimaryBrush, string.IsNullOrEmpty(trackName)
            ? "整首曲目已完成"
            : $"《{trackName}》已完成");
        ClearRings();
    }

    public void UpdateStopped(string reason)
    {
        OnUiThread(() => UpdateStoppedCore(reason));
    }

    /// <summary>界面已去掉自动对齐诊断文本，保持极简。</summary>
    public void UpdateDetection(string text)
    {
    }

    private void UpdateStoppedCore(string reason)
    {
        if (_isClosing)
        {
            return;
        }

        HideToast();
        _notationErrorTimer?.Stop();
        _errorPressStart = 0;
        _errorPressEndExclusive = 0;
        StopSlideAnimation();
        FinishEntryAnimation();
        _chipsTransform.X = 0;
        _historyPresses = [];
        _previewPresses = [];
        _notationNotes = [];
        _historySize = 0;
        _visiblePreviewCount = 0;
        _chipsStartPressIndex = -1;
        _chipsLoadedEndExclusive = -1;
        _chipsLastMeasureIndex = null;
        _chipsFallbackEndX = 0d;
        _lastCompletedPressAt = 0;
        _lastPressSlideDurationMs = BaseSlideDurationMs;
        _satisfiedGlobal.Clear();
        _activePressIndex = -1;
        _hasSegment = false;
        NotationView.Clear();
        NotationView.Visibility = Visibility.Collapsed;
        NotationHost.Visibility = Visibility.Collapsed;
        ClearRings();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SetClickThrough(true);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _isClosing = true;
        _renderTimer.Stop();
        _followTimer.Stop();
        _toastTimer?.Stop();
        _notationErrorTimer?.Stop();
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        ExitRequested?.Invoke();
    }

    private int FindCurrentOrder(char key, HashSet<int> satisfied)
    {
        for (var i = 0; i < _segmentPresses.Length; i++)
        {
            if (!satisfied.Contains(i) && _segmentPresses[i].Keys.Contains(key))
            {
                return i;
            }
        }

        return -1;
    }

    private void ClearRings()
    {
        foreach (var visual in _keys.Values)
        {
            OverlayCanvas.Children.Remove(visual.Root);
        }

        _keys.Clear();
    }

    private void RebuildRings(IReadOnlyDictionary<char, GuidedKeyPosition> positions)
    {
        ClearRings();

        var thickness = Math.Max(2.0, (KeyLayout?.RingThickness ?? 3.8) * LayoutScale);
        foreach (var key in _segmentPresses.SelectMany(p => p.Keys).Distinct())
        {
            if (!positions.TryGetValue(key, out var position))
            {
                continue;
            }

            var visual = new KeyVisual(key, position, thickness);
            _keys[key] = visual;
            OverlayCanvas.Children.Add(visual.Root);
        }
    }

    private void UpdateBounds()
    {
        if (_gameHandle == 0)
        {
            return;
        }

        var rect = SystemControl.GetCaptureRect(_gameHandle);
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        var scale = DpiHelper.GetScale(_gameHandle);
        _dpiScaleX = scale.X <= 0 ? 1 : scale.X;
        _dpiScaleY = scale.Y <= 0 ? 1 : scale.Y;

        Left = rect.Left / _dpiScaleX;
        Top = rect.Top / _dpiScaleY;
        Width = rect.Width / _dpiScaleX;
        Height = rect.Height / _dpiScaleY;
        FitStatusPanel();
    }

    private void FollowGameWindow()
    {
        if (_gameHandle == 0 || _isClosing)
        {
            return;
        }

        var rect = SystemControl.GetCaptureRect(_gameHandle);
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        var expectedWidth = rect.Width / _dpiScaleX;
        var expectedHeight = rect.Height / _dpiScaleY;
        if (Math.Abs(Width - expectedWidth) > 0.5 || Math.Abs(Height - expectedHeight) > 0.5
            || Math.Abs(Left - rect.Left / _dpiScaleX) > 0.5 || Math.Abs(Top - rect.Top / _dpiScaleY) > 0.5)
        {
            UpdateBounds();
        }

        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd != 0)
        {
            _ = SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }
    }

    public void SetClickThrough(bool enabled)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == 0)
        {
            return;
        }

        var style = User32.GetWindowLong(hwnd, User32.WindowLongFlags.GWL_EXSTYLE);
        var value = (long)style;
        if (enabled)
        {
            value |= (long)User32.WindowStylesEx.WS_EX_TRANSPARENT;
            value |= (long)User32.WindowStylesEx.WS_EX_LAYERED;
            value |= (long)User32.WindowStylesEx.WS_EX_TOOLWINDOW;
            value |= (long)User32.WindowStylesEx.WS_EX_NOACTIVATE;
        }
        else
        {
            value &= ~(long)User32.WindowStylesEx.WS_EX_TRANSPARENT;
            value &= ~(long)User32.WindowStylesEx.WS_EX_NOACTIVATE;
        }

        User32.SetWindowLong(hwnd, User32.WindowLongFlags.GWL_EXSTYLE, (nint)value);
    }

    private void FitStatusPanel()
    {
        var maxPanelWidth = Math.Max(280, Width - 110);
        StatusPanel.MaxWidth = maxPanelWidth;
        _maxContentWidth = Math.Clamp(maxPanelWidth, 280, 960);
        UpdateViewportSizing();
        NotationHost.Width = _maxContentWidth;
        NotationView.Width = Math.Max(240, _maxContentWidth - 18);
    }

    private void UpdateViewportSizing()
    {
        var desired = _maxContentWidth;
        if (NotationMode == MusicNotationMode.None && _chips.Count > 0 && _chipsFallbackEndX > 0d)
        {
            // 没有乐谱且键帽总宽小于视口上限时，视口收缩贴合内容宽度，使一排 1:1 键帽严格水平居中
            var lastPress = _chips.LastOrDefault(c => c.Kind == ChipKind.Press);
            var trimmed = lastPress != null ? Math.Max(48d, _chipsFallbackEndX - MusicChipMetrics.ArrowSlotWidth) : _chipsFallbackEndX;
            desired = Math.Min(_maxContentWidth, Math.Max(48d, trimmed + 8d));
        }

        ChipViewport.Width = desired;
        KeyChips.Width = desired;
        KeyChips.Height = ChipViewport.Height;
    }

    private void ResetChipStream(int startPressIndex)
    {
        _chips.Clear();
        _chipsTransform.X = 0d;
        _chipsFallbackEndX = 0d;
        _chipsStartPressIndex = startPressIndex;
        _chipsLoadedEndExclusive = startPressIndex;
        _chipsLastMeasureIndex = null;
    }

    private void TrimChipStream(int newStart)
    {
        if (_chips.Count == 0)
        {
            _chipsStartPressIndex = newStart;
            _chipsLoadedEndExclusive = Math.Max(_chipsLoadedEndExclusive, newStart);
            return;
        }

        if (newStart <= _chipsStartPressIndex)
        {
            return;
        }

        var removedAny = false;
        while (_chips.Count > 0)
        {
            var first = _chips[0];
            if (first.Kind == ChipKind.Press && first.GlobalIndex >= newStart)
            {
                break;
            }

            _chips.RemoveAt(0);
            removedAny = true;
        }

        if (removedAny)
        {
            _chipsStartPressIndex = newStart;
        }

        if (_chips.Count == 0)
        {
            _chipsTransform.X = 0d;
            _chipsFallbackEndX = 0d;
            _chipsStartPressIndex = newStart;
            _chipsLoadedEndExclusive = Math.Max(_chipsLoadedEndExclusive, newStart);
            _chipsLastMeasureIndex = null;
        }
    }

    private double SyncChips(int newStart, int newEndExclusive, bool reset, List<ChipVisual> newEntries)
    {
        if (reset)
        {
            ResetChipStream(newStart);
        }
        else
        {
            TrimChipStream(newStart);
        }

        UpdateExistingChipRoles();

        var hasExisting = _chips.Count > 0;
        var existingRightVisual = _chipsFallbackEndX + _chipsTransform.X;
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var loadedEnd = _chipsLoadedEndExclusive;
        var segmentEnd = _segmentFirstPressIndex + _segmentPresses.Length;
        var availableEnd = segmentEnd + _previewPresses.Length;
        var maxEnd = Math.Min(newEndExclusive, availableEnd);

        for (var index = loadedEnd; index < maxEnd; index++)
        {
            if (!TryGetLoadedPress(index, out var press))
            {
                break;
            }

            var isHistory = index < _segmentFirstPressIndex;
            var isCurrent = !isHistory && index < segmentEnd;
            var isPreview = !isHistory && !isCurrent;
            AppendMeasureBarIfNeeded(press.MeasureIndex, newEntries);

            var chip = ChipVisual.CreatePress(
                press.Display,
                pixelsPerDip,
                isCurrent ? index - _segmentFirstPressIndex : -1,
                isPreview,
                index,
                isHistory);
            chip.FallbackX = _chipsFallbackEndX;
            _chipsFallbackEndX += chip.VisualWidth;
            _chips.Add(chip);
            newEntries.Add(chip);
            _chipsLoadedEndExclusive = index + 1;
        }

        RefreshLastArrowVisibility();

        if (!hasExisting || newEntries.Count == 0)
        {
            return 0d;
        }

        var viewportWidth = ResolveChipViewportWidth();
        return viewportWidth > 0d ? Math.Max(0d, viewportWidth - existingRightVisual) : 0d;
    }

    private void RefreshLastArrowVisibility()
    {
        var lastPressIdx = -1;
        for (var i = _chips.Count - 1; i >= 0; i--)
        {
            if (_chips[i].Kind == ChipKind.Press)
            {
                lastPressIdx = i;
                break;
            }
        }

        for (var i = 0; i < _chips.Count; i++)
        {
            if (_chips[i].Kind == ChipKind.Press)
            {
                _chips[i].IsLast = i == lastPressIdx;
            }
        }
    }

    private bool TryGetLoadedPress(int index, out MusicGuidedPress press)
    {
        var historyStart = _segmentFirstPressIndex - _historyPresses.Length;
        if (index >= historyStart && index < _segmentFirstPressIndex)
        {
            press = _historyPresses[index - historyStart];
            return true;
        }

        var segmentEnd = _segmentFirstPressIndex + _segmentPresses.Length;
        if (index >= _segmentFirstPressIndex && index < segmentEnd)
        {
            press = _segmentPresses[index - _segmentFirstPressIndex];
            return true;
        }

        if (index >= segmentEnd && index < segmentEnd + _previewPresses.Length)
        {
            press = _previewPresses[index - segmentEnd];
            return true;
        }

        press = null!;
        return false;
    }

    private void UpdateExistingChipRoles()
    {
        var segmentEnd = _segmentFirstPressIndex + _segmentPresses.Length;
        foreach (var chip in _chips)
        {
            if (chip.Kind != ChipKind.Press || chip.GlobalIndex < 0)
            {
                continue;
            }

            var isHistory = chip.GlobalIndex < _segmentFirstPressIndex;
            var isCurrent = !isHistory && chip.GlobalIndex < segmentEnd;
            var isPreview = !isHistory && !isCurrent;
            var localIndex = isCurrent ? chip.GlobalIndex - _segmentFirstPressIndex : -1;
            chip.SetRole(localIndex, isPreview, isHistory);
        }
    }

    private void AppendMeasureBarIfNeeded(int measureIndex, List<ChipVisual> newEntries)
    {
        if (measureIndex < 0)
        {
            return;
        }

        if (_chipsLastMeasureIndex.HasValue && _chipsLastMeasureIndex.Value != measureIndex)
        {
            var bar = ChipVisual.CreateMeasureBar(measureIndex);
            bar.FallbackX = _chipsFallbackEndX;
            _chipsFallbackEndX += bar.VisualWidth;
            _chips.Add(bar);
            newEntries.Add(bar);
        }

        _chipsLastMeasureIndex = measureIndex;
    }

    private double ResolveChipViewportWidth()
    {
        if (!double.IsNaN(ChipViewport.Width) && ChipViewport.Width > 0d)
        {
            return ChipViewport.Width;
        }

        return ChipViewport.ActualWidth > 0d ? ChipViewport.ActualWidth : 0d;
    }

    private void ComputeScrollTarget(int satisfiedCount, out double chipTarget, out double notationTarget)
    {
        chipTarget = 0d;
        notationTarget = 0d;
        if (_segmentPresses.Length == 0 && _previewPresses.Length == 0)
        {
            return;
        }

        var baseStart = Math.Max(0, _segmentFirstPressIndex - _historyPresses.Length);
        var desiredStart = Math.Max(0, _segmentFirstPressIndex + satisfiedCount - _historySize);
        var targetStart = Math.Max(baseStart, desiredStart);

        if (_chipsLoadedEndExclusive > baseStart)
        {
            targetStart = Math.Min(targetStart, _chipsLoadedEndExclusive - 1);
        }

        if (NotationMode != MusicNotationMode.None
            && _notationNotes.Count > 0
            && NotationView.TryGetPressScrollOffsetX(targetStart, out var scrollOffset))
        {
            chipTarget = scrollOffset;
            notationTarget = scrollOffset;
            return;
        }

        if (TryGetChipFallbackX(_chips, targetStart, out var fallbackX))
        {
            chipTarget = -fallbackX;
            notationTarget = chipTarget;
        }
    }

    private static double ComputePressSlideDuration(long intervalMs)
    {
        if (intervalMs <= 0 || intervalMs >= 2000)
        {
            return BaseSlideDurationMs;
        }

        return Math.Clamp(intervalMs, MinSlideDurationMs, BaseSlideDurationMs);
    }

    private double ResolveTransitionDuration()
    {
        if (_lastCompletedPressAt <= 0)
        {
            return BaseSlideDurationMs;
        }

        var elapsed = Environment.TickCount64 - _lastCompletedPressAt;
        if (elapsed < 0 || elapsed > 250)
        {
            return BaseSlideDurationMs;
        }

        return Math.Max(MinSlideDurationMs, _lastPressSlideDurationMs - elapsed);
    }

    private void StartSlideAnimation(double chipTarget, double notationTarget, double durationMs)
    {
        _slideVersion++;
        _slideTracks.Clear();

        if (!_renderTimer.IsEnabled)
        {
            _chipsTransform.X = chipTarget;
            if (NotationMode != MusicNotationMode.None && _notationNotes.Count > 0)
            {
                NotationView.ScrollOffsetX = notationTarget;
            }

            return;
        }

        AddSlideTrack(_slideTracks, _chipsTransform.X, chipTarget, value => _chipsTransform.X = value);
        if (NotationMode != MusicNotationMode.None && _notationNotes.Count > 0)
        {
            AddSlideTrack(_slideTracks, NotationView.ScrollOffsetX, notationTarget, value => NotationView.ScrollOffsetX = value);
        }

        if (_slideTracks.Count == 0)
        {
            FinishSlideAnimation();
            return;
        }

        _slideStartedAt = Environment.TickCount64;
        _slideDurationMs = Math.Max(1d, durationMs);
    }

    private static void AddSlideTrack(List<SlideTrack> tracks, double from, double to, Action<double> apply)
    {
        if (Math.Abs(to - from) <= 0.01d)
        {
            return;
        }

        tracks.Add(new SlideTrack(apply, from, to));
    }

    private void StopSlideAnimation()
    {
        _slideVersion++;
        _slideTracks.Clear();
    }

    private void FinishSlideAnimation()
    {
        var version = ++_slideVersion;
        if (_slideTracks.Count == 0)
        {
            return;
        }

        var tracks = _slideTracks.ToArray();
        _slideTracks.Clear();
        foreach (var track in tracks)
        {
            if (_slideVersion != version)
            {
                return;
            }

            track.Apply(track.To);
        }
    }

    private void StartEntryAnimation(IReadOnlyList<ChipVisual> newEntries, double notationEntryOffset, double durationMs)
    {
        var transforms = new List<EntryTransformTrack>();
        if (newEntries.Count > 0)
        {
            var chipEntryOffset = newEntries[0].EntryTransform.X;
            if (chipEntryOffset > 0.5d)
            {
                foreach (var chip in newEntries)
                {
                    transforms.Add(new EntryTransformTrack(chip.EntryTransform, chipEntryOffset));
                }
            }
            else
            {
                foreach (var chip in newEntries)
                {
                    chip.EntryTransform.X = 0d;
                }
            }
        }

        var hasNotationEntry = notationEntryOffset > 0.5d
                               && NotationMode != MusicNotationMode.None
                               && _notationNotes.Count > 0;
        if (NotationMode != MusicNotationMode.None && _notationNotes.Count > 0)
        {
            NotationView.NewNotesEntryOffsetX = hasNotationEntry ? notationEntryOffset : 0d;
        }

        if (transforms.Count == 0 && !hasNotationEntry)
        {
            return;
        }

        if (!_renderTimer.IsEnabled)
        {
            foreach (var track in transforms)
            {
                track.Transform.X = 0d;
            }

            if (hasNotationEntry)
            {
                NotationView.NewNotesEntryOffsetX = 0d;
            }

            return;
        }

        _entryAnimation = new EntryAnimation(
            Environment.TickCount64,
            Math.Max(1d, durationMs),
            transforms,
            hasNotationEntry ? notationEntryOffset : 0d);
    }

    private void FinishEntryAnimation()
    {
        var animation = _entryAnimation;
        if (animation == null)
        {
            return;
        }

        _entryAnimation = null;
        foreach (var track in animation.Transforms)
        {
            if (_entryAnimation != null)
            {
                return;
            }

            track.Transform.X = 0d;
        }

        if (animation.NotationFrom > 0d)
        {
            NotationView.NewNotesEntryOffsetX = 0d;
        }
    }

    private void UpdateChipLayout()
    {
        var useNotation = NotationMode != MusicNotationMode.None && _notationNotes.Count > 0;
        foreach (var chip in _chips)
        {
            var left = chip.FallbackX;
            if (useNotation)
            {
                if (chip.Kind == ChipKind.Press)
                {
                    if (NotationView.TryGetPressCenterX(chip.GlobalIndex, out var centerX))
                    {
                        left = centerX - chip.BoxWidth / 2d;
                    }
                }
                else if (chip.MeasureIndex >= 0
                         && NotationView.TryGetMeasureBarCenterX(chip.MeasureIndex, out var barX))
                {
                    left = barX - chip.VisualWidth / 2d;
                }
            }

            chip.CanvasLeft = left;
        }
    }

    private static bool TryGetChipFallbackX(IReadOnlyList<ChipVisual> chips, int globalIndex, out double x)
    {
        foreach (var chip in chips)
        {
            if (chip.Kind == ChipKind.Press && chip.GlobalIndex == globalIndex)
            {
                x = chip.FallbackX;
                return true;
            }
        }

        x = 0d;
        return false;
    }

    private void UpdateSlideAnimations(long now)
    {
        if (_slideTracks.Count > 0)
        {
            var version = _slideVersion;
            var tracks = _slideTracks.ToArray();
            var elapsed = Math.Max(0, now - _slideStartedAt);
            var t = Math.Clamp(elapsed / Math.Max(1d, _slideDurationMs), 0d, 1d);
            var eased = 1d - Math.Pow(1d - t, 3d);
            foreach (var track in tracks)
            {
                if (_slideVersion != version)
                {
                    break;
                }

                track.Apply(track.From + (track.To - track.From) * eased);
            }

            if (t >= 1d && _slideVersion == version)
            {
                FinishSlideAnimation();
            }
        }

        UpdateEntryAnimation(now);
    }

    private void UpdateEntryAnimation(long now)
    {
        var animation = _entryAnimation;
        if (animation == null)
        {
            return;
        }

        var elapsed = Math.Max(0, now - animation.StartedAt);
        var t = Math.Clamp(elapsed / Math.Max(1d, animation.DurationMs), 0d, 1d);
        var remaining = (1d - t) * (1d - t) * (1d - t);
        foreach (var track in animation.Transforms)
        {
            if (!ReferenceEquals(_entryAnimation, animation))
            {
                return;
            }

            track.Transform.X = track.From * remaining;
        }

        if (!ReferenceEquals(_entryAnimation, animation))
        {
            return;
        }

        if (animation.NotationFrom > 0d)
        {
            NotationView.NewNotesEntryOffsetX = animation.NotationFrom * remaining;
            if (!ReferenceEquals(_entryAnimation, animation))
            {
                return;
            }
        }

        if (t >= 1d)
        {
            FinishEntryAnimation();
        }
    }

    private void RefreshNotation()
    {
        if (NotationMode == MusicNotationMode.None || _notationNotes.Count == 0)
        {
            NotationHost.Visibility = Visibility.Collapsed;
            NotationView.Visibility = Visibility.Collapsed;
            NotationView.Clear();
            return;
        }

        var keyNotes = KeyMidiNotes ?? new Dictionary<char, int>();
        NotationHost.Visibility = Visibility.Visible;
        NotationView.Visibility = Visibility.Visible;
        NotationView.SetState(
            NotationMode,
            _notationNotes,
            keyNotes,
            _segmentFirstPressIndex,
            _segmentPresses.Length,
            _satisfiedGlobal,
            _activePressIndex,
            _errorPressStart,
            _errorPressEndExclusive);
    }

    private DispatcherTimer CreateNotationErrorTimer()
    {
        var timer = new DispatcherTimer { Interval = ErrorFlashDuration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_isClosing)
            {
                _errorPressStart = 0;
                _errorPressEndExclusive = 0;
                RestoreCurrentChipColors();
                RefreshNotation();
            }
        };
        return timer;
    }

    private void RestoreCurrentChipColors()
    {
        var segmentEnd = _segmentFirstPressIndex + _segmentPresses.Length;
        var activeLocal = _activePressIndex >= _segmentFirstPressIndex
            ? _activePressIndex - _segmentFirstPressIndex
            : -1;
        foreach (var chip in _chips)
        {
            if (chip.Kind != ChipKind.Press)
            {
                continue;
            }

            var isHistory = chip.GlobalIndex < _segmentFirstPressIndex;
            var isCurrent = !isHistory && chip.GlobalIndex < segmentEnd;
            var isPreview = !isHistory && !isCurrent;
            if (isHistory)
            {
                chip.ApplySatisfied();
            }
            else if (isPreview)
            {
                chip.ApplyPreview();
            }
            else if (_satisfiedGlobal.Contains(chip.GlobalIndex))
            {
                chip.ApplySatisfied();
            }
            else if (chip.LocalIndex == activeLocal)
            {
                chip.ApplyActive(false);
            }
            else
            {
                chip.ApplyUpcoming();
            }
        }
    }

    private void ShowToast(Brush indicatorBrush, Brush textBrush, string text)
    {
        _toastTimer?.Stop();
        HintIndicator.Background = indicatorBrush;
        HintText.Foreground = textBrush;
        HintText.Text = text;
        ToastBanner.Visibility = Visibility.Visible;
    }

    private void ShowTransientToast(Brush indicatorBrush, Brush textBrush, string text, int durationMs = 2200)
    {
        ShowToast(indicatorBrush, textBrush, text);

        _toastTimer ??= CreateToastTimer();
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromMilliseconds(durationMs);
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer?.Stop();
        ToastBanner.Visibility = Visibility.Collapsed;
        HintText.Text = string.Empty;
    }

    private DispatcherTimer CreateToastTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_isClosing)
            {
                ToastBanner.Visibility = Visibility.Collapsed;
            }
        };
        return timer;
    }

    private bool IsGameActive()
    {
        var now = Environment.TickCount64;
        if (now - _gameActiveCheckedAt < GameActiveCheckInterval)
        {
            return _gameActiveCached;
        }

        _gameActiveCheckedAt = now;
        _gameActiveCached = SystemControl.IsGenshinImpactActiveByProcess();
        return _gameActiveCached;
    }

    private void RenderFrame()
    {
        if (_isClosing || _isRendering)
        {
            return;
        }

        _isRendering = true;
        try
        {
            RenderFrameCore();
        }
        finally
        {
            _isRendering = false;
        }
    }

    private void RenderFrameCore()
    {
        var gameActive = IsGameActive();
        if (gameActive && IsKeyDown((int)User32.VK.VK_ESCAPE))
        {
            if (!_escapeHeld)
            {
                _escapeHeld = true;
                ExitRequested?.Invoke();
                if (_isClosing)
                {
                    return;
                }
            }
        }
        else
        {
            _escapeHeld = false;
        }

        PollCalibration(gameActive);
        if (_isClosing)
        {
            return;
        }

        PumpSession();
        if (_isClosing)
        {
            return;
        }

        var now = Environment.TickCount64;
        UpdateSlideAnimations(now);

        if (_keys.Count == 0)
        {
            return;
        }

        var period = Math.Max(200, PulsePeriod.TotalMilliseconds);
        var phase = (now - _pulseStart) / period;

        foreach (var visual in _keys.Values)
        {
            visual.Render(phase, now);
        }
    }

    private void PumpSession()
    {
        if (_isPumping || _session == null)
        {
            return;
        }

        _isPumping = true;
        try
        {
            _session.Pump();
        }
        finally
        {
            _isPumping = false;
        }
    }

    private void PollCalibration(bool gameActive)
    {
        if (KeyLayout == null || _isClosing || _session == null)
        {
            return;
        }

        var ctrlDown = gameActive && IsKeyDown(VkControl);
        UpdateCalibrationFooterVisibility(ctrlDown);

        if (!ctrlDown)
        {
            if (_downKeys.Count > 0)
            {
                _downKeys.Clear();
            }

            return;
        }

        var layout = KeyLayout;
        var step = IsKeyDown(VkShift) ? 10d : 1d;
        var changed = false;

        if (PressedOnce(VkLeft))
        {
            layout.BaseX -= step;
            changed = true;
        }

        if (PressedOnce(VkRight))
        {
            layout.BaseX += step;
            changed = true;
        }

        if (PressedOnce(VkUp))
        {
            layout.BaseY -= step;
            changed = true;
        }

        if (PressedOnce(VkDown))
        {
            layout.BaseY += step;
            changed = true;
        }

        if (PressedOnce(VkOemMinus))
        {
            layout.ColumnSpacing = Math.Max(10, layout.ColumnSpacing - step);
            changed = true;
        }

        if (PressedOnce(VkOemPlus))
        {
            layout.ColumnSpacing += step;
            changed = true;
        }

        if (PressedOnce(VkOem4))
        {
            layout.RowIndent = Math.Max(0, layout.RowIndent - step);
            changed = true;
        }

        if (PressedOnce(VkOem6))
        {
            layout.RowIndent += step;
            changed = true;
        }

        if (PressedOnce(VkOemComma))
        {
            layout.RowSpacing = Math.Max(10, layout.RowSpacing - step);
            changed = true;
        }

        if (PressedOnce(VkOemPeriod))
        {
            layout.RowSpacing += step;
            changed = true;
        }

        if (PressedOnce(VkPrior))
        {
            layout.RingRadius = Math.Max(8, layout.RingRadius - step);
            changed = true;
        }

        if (PressedOnce(VkNext))
        {
            layout.RingRadius += step;
            changed = true;
        }

        if (changed)
        {
            ApplyCalibration();
        }
        else if (PressedOnce(VkR))
        {
            RedetectKeys();
        }
        else if (PressedOnce(VkReturn))
        {
            ShowCalibrationStatus();
        }
    }

    private void UpdateCalibrationFooterVisibility(bool visible)
    {
        if (_calibrationOverlayVisible == visible)
        {
            return;
        }

        _calibrationOverlayVisible = visible;
        if (visible)
        {
            RefreshCalibrationCoordText();
            CalibrationFooter.Visibility = Visibility.Visible;
        }
        else
        {
            CalibrationFooter.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshCalibrationCoordText()
    {
        var layout = KeyLayout;
        if (layout == null)
        {
            return;
        }

        CalibrationCoordText.Text =
            $"X {layout.BaseX:0.0}  Y {layout.BaseY:0.0}  ·  键距 {layout.ColumnSpacing:0.0}  ·  "
            + $"排距 {layout.RowSpacing:0.0}  ·  缩进 {layout.RowIndent:0.0}  ·  半径 {layout.RingRadius:0.0}（自动保存）";
    }

    private async void RedetectKeys()
    {
        if (_isPumping || _session == null)
        {
            return;
        }

        _isPumping = true;
        try
        {
            if (!await _session.RedetectKeysAsync())
            {
                ShowTransientToast(BlueChordBrush, SlateDarkTextBrush, "未在当前画面中识别到琴键，保留现有参数", 2200);
            }
            else
            {
                RefreshCalibrationCoordText();
                ShowTransientToast(BluePrimaryBrush, SlateDarkTextBrush, "已重新识别琴键位置", 1800);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"重新识别键位失败：{ex}");
        }
        finally
        {
            _isPumping = false;
        }
    }

    private void ApplyCalibration()
    {
        if (_isPumping || _session == null)
        {
            return;
        }

        if (KeyLayout != null)
        {
            KeyLayout.ManualCalibrated = true;
        }

        _isPumping = true;
        try
        {
            _session.RefreshLayout();
        }
        finally
        {
            _isPumping = false;
        }

        RefreshCalibrationCoordText();
        ShowCalibrationStatus();
    }

    private void ShowCalibrationStatus()
    {
        var layout = KeyLayout;
        if (layout == null || _isClosing)
        {
            return;
        }

        RefreshCalibrationCoordText();
        ShowTransientToast(BlueBrightBrush, SlateDarkTextBrush,
            $"已保存微调：X {layout.BaseX:0}  Y {layout.BaseY:0} · 键距 {layout.ColumnSpacing:0} · 排距 {layout.RowSpacing:0} · 半径 {layout.RingRadius:0}",
            2200);
    }

    private static bool IsKeyDown(int virtualKey)
        => (User32.GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private bool PressedOnce(int virtualKey)
    {
        if (!IsKeyDown(virtualKey))
        {
            _downKeys.Remove(virtualKey);
            return false;
        }

        return _downKeys.Add(virtualKey);
    }

    private enum KeyVisualState
    {
        Hidden,
        Upcoming,
        Active,
        ChordPartial,
        PinnedSatisfied
    }

    /// <summary>
    /// 单个琴键上的灰白蓝引导 UI：
    /// - 原本的 270° 主引导圆弧（底部留 45° 缺口）：待按时直接向音符中心微幅内收（1.02 <-> 0.91）；
    /// - 琴键中心半透明圆形柔光：待按时与内收同步一闪一闪，直观提示要按的键；
    /// - 12 点钟方向 1:1 小圆角正方形微标：待按显示步骤号，正确按下后切换矢量对勾并 1:1 固定在原位不消失。
    /// </summary>
    private sealed class KeyVisual
    {
        private const double GapHalfAngle = 45d;

        private readonly List<RingShape> _ring = [];
        private readonly ScaleTransform _ringScale = new(1, 1);
        private readonly ScaleTransform _centerDotScale = new(1, 1);
        private readonly ScaleTransform _badgeScale = new(1, 1);

        private readonly Ellipse _centerDot;
        private readonly Border _badgeBorder;
        private readonly TextBlock _badgeOrderText;
        private readonly Viewbox _badgeCheckBox;
        private readonly Path _badgeCheckPath;

        private KeyVisualState _state = KeyVisualState.Hidden;
        private int _stepNumber;
        private bool _isChord;
        private long _revealStart = -1;
        private long _errorStart = -1;

        public KeyVisual(char key, GuidedKeyPosition position, double thickness)
        {
            Key = key;

            var radius = Math.Max(8, position.Size / 2);
            var box = radius * 2 * 1.7;

            Root = new Canvas
            {
                Width = box,
                Height = box,
                IsHitTestVisible = false,
                Opacity = 0
            };
            Canvas.SetLeft(Root, position.X - box / 2);
            Canvas.SetTop(Root, position.Y - box / 2);

            var center = box / 2;

            // 1. 要按键正中央半透明圆形（待按时一闪一闪）
            var dotDiameter = Math.Max(14, radius * 1.18);
            _centerDot = new Ellipse
            {
                Width = dotDiameter,
                Height = dotDiameter,
                Fill = CenterBlinkFillBrush,
                Stroke = CenterBlinkStrokeBrush,
                StrokeThickness = 1.2,
                Opacity = 0,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _centerDotScale
            };
            Canvas.SetLeft(_centerDot, center - dotDiameter / 2);
            Canvas.SetTop(_centerDot, center - dotDiameter / 2);
            Root.Children.Add(_centerDot);

            // 2. 原本的 270° 主引导圆弧（待按时向音符中心微幅内收，按对后 1:1 原位固定不消失）
            var ringHost = CreateLayer(box, _ringScale);
            AddArc(ringHost, _ring, center, radius, thickness * 2.25, RingHaloBrush, 0.52, false);
            AddArc(ringHost, _ring, center, radius, thickness, BlueBrightBrush, 1.0, true);
            Root.Children.Add(ringHost);

            // 3. 12 点钟方向 1:1 小圆角正方形微标
            var badgeSize = Math.Clamp(radius * 0.42, 18, 26);
            _badgeOrderText = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas, Segoe UI"),
                FontSize = Math.Clamp(badgeSize * 0.54, 9.5, 13.5),
                FontWeight = FontWeights.Bold,
                Foreground = BluePrimaryBrush,
                Text = string.Empty
            };

            _badgeCheckPath = new Path
            {
                Data = CheckGlyphGeometry,
                Stroke = BluePrimaryBrush,
                StrokeThickness = 2.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            _badgeCheckBox = new Viewbox
            {
                Width = badgeSize * 0.56,
                Height = badgeSize * 0.56,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = _badgeCheckPath
            };

            var badgeContent = new Grid();
            badgeContent.Children.Add(_badgeOrderText);
            badgeContent.Children.Add(_badgeCheckBox);

            _badgeBorder = new Border
            {
                Width = badgeSize,
                Height = badgeSize,
                CornerRadius = new CornerRadius(5),
                Background = BadgeActiveBgBrush,
                BorderBrush = BluePrimaryBrush,
                BorderThickness = new Thickness(1.4),
                Child = badgeContent,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _badgeScale,
                Effect = new DropShadowEffect
                {
                    BlurRadius = 7,
                    ShadowDepth = 1.5,
                    Direction = 270,
                    Opacity = 0.35,
                    Color = Color.FromRgb(0x0F, 0x17, 0x2A)
                }
            };

            Canvas.SetLeft(_badgeBorder, center - badgeSize / 2);
            Canvas.SetTop(_badgeBorder, center - radius - badgeSize * 0.62);
            Root.Children.Add(_badgeBorder);
        }

        public char Key { get; }

        public Canvas Root { get; }

        public bool IsVisibleState => _state != KeyVisualState.Hidden;

        public void SetHidden()
        {
            _state = KeyVisualState.Hidden;
            _errorStart = -1;
            _revealStart = -1;
            Root.Opacity = 0;
            _centerDot.Opacity = 0;
        }

        public void SetUpcoming(int stepNumber)
        {
            _state = KeyVisualState.Upcoming;
            _stepNumber = stepNumber;
            _isChord = false;
            _errorStart = -1;
            _revealStart = -1;
            ApplyStaticVisual();
        }

        public void SetActive(int stepNumber, bool isChord, long now)
        {
            var needsReveal = _state != KeyVisualState.Active || _stepNumber != stepNumber;
            _state = KeyVisualState.Active;
            _stepNumber = stepNumber;
            _isChord = isChord;
            _errorStart = -1;
            if (needsReveal)
            {
                _revealStart = now;
            }

            ApplyStaticVisual();
        }

        public void SetChordPartial(int stepNumber)
        {
            _state = KeyVisualState.ChordPartial;
            _stepNumber = stepNumber;
            _errorStart = -1;
            _revealStart = -1;
            ApplyStaticVisual();
        }

        public void SetPinnedSatisfied()
        {
            _state = KeyVisualState.PinnedSatisfied;
            _errorStart = -1;
            _revealStart = -1;
            ApplyStaticVisual();
        }

        public void FlashError(long now)
        {
            _errorStart = now;
            ApplyBrush(RedErrorBrush);
            _centerDot.Fill = RedErrorBrush;
            _centerDot.Opacity = 0.28;
            _badgeBorder.BorderBrush = RedErrorBrush;
            _badgeOrderText.Foreground = RedErrorTextBrush;
            SetLayerOpacity(_ring, 1.0);
            _ringScale.ScaleX = _ringScale.ScaleY = 1.03;
            Root.Opacity = 1;
        }

        private void ApplyStaticVisual()
        {
            if (_state == KeyVisualState.Hidden)
            {
                Root.Opacity = 0;
                _centerDot.Opacity = 0;
                return;
            }

            switch (_state)
            {
                case KeyVisualState.Upcoming:
                    Root.Opacity = 0.48;
                    ApplyBrush(SlateUpcomingRingBrush);
                    _ringScale.ScaleX = _ringScale.ScaleY = 1.0;
                    _centerDot.Opacity = 0;
                    _badgeScale.ScaleX = _badgeScale.ScaleY = 0.94;
                    SetLayerOpacity(_ring, 0.72);
                    _badgeBorder.Background = BadgeUpcomingBgBrush;
                    _badgeBorder.BorderBrush = SlateUpcomingRingBrush;
                    _badgeOrderText.Foreground = SlateDarkTextBrush;
                    _badgeOrderText.Text = _stepNumber.ToString();
                    _badgeOrderText.Visibility = Visibility.Visible;
                    _badgeCheckBox.Visibility = Visibility.Collapsed;
                    break;

                case KeyVisualState.Active:
                    Root.Opacity = 1.0;
                    ApplyBrush(_isChord ? BlueSkyBrush : BlueBrightBrush);
                    _centerDot.Fill = _isChord ? CenterChordFillBrush : CenterBlinkFillBrush;
                    _badgeScale.ScaleX = _badgeScale.ScaleY = 1.0;
                    SetLayerOpacity(_ring, 1.0);
                    _badgeBorder.Background = BadgeActiveBgBrush;
                    _badgeBorder.BorderBrush = _isChord ? BlueChordBrush : BluePrimaryBrush;
                    _badgeOrderText.Foreground = _isChord ? BlueChordBrush : BluePrimaryBrush;
                    _badgeOrderText.Text = _stepNumber.ToString();
                    _badgeOrderText.Visibility = Visibility.Visible;
                    _badgeCheckBox.Visibility = Visibility.Collapsed;
                    break;

                case KeyVisualState.ChordPartial:
                    Root.Opacity = 1.0;
                    ApplyBrush(BlueChordBrush);
                    _ringScale.ScaleX = _ringScale.ScaleY = 1.0;
                    _centerDot.Fill = CenterChordFillBrush;
                    _centerDot.Opacity = 0.24;
                    _centerDotScale.ScaleX = _centerDotScale.ScaleY = 1.0;
                    _badgeScale.ScaleX = _badgeScale.ScaleY = 1.0;
                    SetLayerOpacity(_ring, 1.0);
                    _badgeBorder.Background = BadgeChordBgBrush;
                    _badgeBorder.BorderBrush = BlueChordBrush;
                    _badgeCheckPath.Stroke = BlueChordBrush;
                    _badgeOrderText.Visibility = Visibility.Collapsed;
                    _badgeCheckBox.Visibility = Visibility.Visible;
                    break;

                case KeyVisualState.PinnedSatisfied:
                    Root.Opacity = 1.0;
                    ApplyBrush(BlueSteelBrush);
                    _ringScale.ScaleX = _ringScale.ScaleY = 1.0;
                    _centerDot.Opacity = 0;
                    _badgeScale.ScaleX = _badgeScale.ScaleY = 1.0;
                    SetLayerOpacity(_ring, 0.90);
                    _badgeBorder.Background = BadgePinnedBgBrush;
                    _badgeBorder.BorderBrush = BlueSteelBrush;
                    _badgeCheckPath.Stroke = BluePrimaryBrush;
                    _badgeOrderText.Visibility = Visibility.Collapsed;
                    _badgeCheckBox.Visibility = Visibility.Visible;
                    break;
            }
        }

        public void Render(double phase, long now)
        {
            if (_state == KeyVisualState.Hidden)
            {
                return;
            }

            if (_errorStart >= 0)
            {
                if (now - _errorStart >= ErrorFlashDuration.TotalMilliseconds)
                {
                    _errorStart = -1;
                    ApplyStaticVisual();
                    return;
                }

                var pulse = 1.02 + 0.04 * Math.Sin((now - _errorStart) / 55d);
                _ringScale.ScaleX = _ringScale.ScaleY = pulse;
                return;
            }

            if (_state != KeyVisualState.Active)
            {
                return;
            }

            if (_revealStart >= 0)
            {
                var elapsed = now - _revealStart;
                if (elapsed >= RevealDurationMs)
                {
                    _revealStart = -1;
                    Root.Opacity = 1.0;
                    _badgeScale.ScaleX = _badgeScale.ScaleY = 1.0;
                }
                else
                {
                    var t = Math.Clamp(elapsed / RevealDurationMs, 0, 1);
                    var eased = 1 - Math.Pow(1 - t, 3);
                    Root.Opacity = eased;
                    _badgeScale.ScaleX = _badgeScale.ScaleY = 0.85 + 0.15 * eased;
                }
            }
            else
            {
                Root.Opacity = 1.0;
            }

            // 1. 原引导圈向音符微幅内收（1.02 <-> 0.91）
            var wave = 0.5 - 0.5 * Math.Cos(phase * 2 * Math.PI);
            var inwardScale = InwardMaxScale - (InwardMaxScale - InwardMinScale) * wave;
            _ringScale.ScaleX = _ringScale.ScaleY = inwardScale;
            SetLayerOpacity(_ring, 0.86 + 0.14 * wave);

            // 2. 要按键正中央半透明圆形同步一闪一闪
            _centerDot.Opacity = 0.08 + 0.38 * wave;
            var dotScale = 0.92 + 0.10 * wave;
            _centerDotScale.ScaleX = _centerDotScale.ScaleY = dotScale;
        }

        private void ApplyBrush(Brush brush)
        {
            foreach (var shape in _ring.Where(x => x.Tinted))
            {
                shape.Shape.Stroke = brush;
            }
        }

        private static void SetLayerOpacity(List<RingShape> layer, double factor)
        {
            foreach (var shape in layer)
            {
                shape.Shape.Opacity = shape.BaseOpacity * factor;
            }
        }

        private static Canvas CreateLayer(double size, ScaleTransform scale)
        {
            return new Canvas
            {
                Width = size,
                Height = size,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = scale
            };
        }

        private static void AddArc(Canvas host, List<RingShape> layer, double center, double radius,
            double thickness, Brush brush, double opacity, bool tinted = true)
        {
            var gap = GapHalfAngle * Math.PI / 180d;
            var startAngle = Math.PI / 2 + gap;
            var endAngle = Math.PI / 2 - gap;

            var figure = new PathFigure
            {
                StartPoint = new Point(center + radius * Math.Cos(startAngle), center + radius * Math.Sin(startAngle)),
                IsClosed = false,
                IsFilled = false
            };
            figure.Segments.Add(new ArcSegment
            {
                Point = new Point(center + radius * Math.Cos(endAngle), center + radius * Math.Sin(endAngle)),
                Size = new Size(radius, radius),
                IsLargeArc = true,
                SweepDirection = SweepDirection.Clockwise
            });

            var path = new Path
            {
                Data = new PathGeometry([figure]),
                Stroke = brush,
                StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Opacity = opacity,
                IsHitTestVisible = false
            };

            host.Children.Add(path);
            layer.Add(new RingShape(path, opacity, tinted));
        }

        private sealed record RingShape(Shape Shape, double BaseOpacity, bool Tinted);
    }

    /// <summary>
    /// 顶部独立 1:1 圆角矩形键帽 + 右侧 > 顺序箭头（或小节线）。
    /// </summary>
    private sealed class ChipVisual : INotifyPropertyChanged
    {
        private Brush _background = ChipUpcomingBgBrush;
        private Brush _borderBrush = ChipUpcomingBorderBrush;
        private Thickness _borderThickness = ChipNormalBorderThickness;
        private Brush _foreground = ChipUpcomingTextBrush;
        private Brush _accentBarBrush = BlueBrightBrush;
        private Visibility _accentBarVisibility = Visibility.Collapsed;
        private Visibility _checkVisibility = Visibility.Collapsed;
        private double _cardOpacity = 0.88;
        private Brush _arrowBrush = ArrowUpcomingBrush;
        private double _arrowOpacity = 0.72;
        private bool _isLast;
        private double _canvasLeft;

        public event PropertyChangedEventHandler? PropertyChanged;

        public ChipKind Kind { get; init; }

        public string Text { get; init; } = string.Empty;

        public bool IsPreview { get; private set; }

        public bool IsHistory { get; private set; }

        public int GlobalIndex { get; init; } = -1;

        public int LocalIndex { get; private set; } = -1;

        public int MeasureIndex { get; init; } = -1;

        public double FontSize { get; init; } = 19;

        public double BoxWidth { get; init; } = MusicChipMetrics.PressBoxSize;

        public double VisualWidth { get; init; } = MusicChipMetrics.MeasureBarWidth;

        public double FallbackX { get; set; }

        public bool IsLast
        {
            get => _isLast;
            set
            {
                if (_isLast == value)
                {
                    return;
                }

                _isLast = value;
                OnPropertyChanged(nameof(ArrowVisibility));
            }
        }

        public double CanvasLeft
        {
            get => _canvasLeft;
            set
            {
                if (Math.Abs(_canvasLeft - value) < 0.001d)
                {
                    return;
                }

                _canvasLeft = value;
                OnPropertyChanged(nameof(CanvasLeft));
            }
        }

        public TranslateTransform EntryTransform { get; } = new();

        public Brush Background
        {
            get => _background;
            private set { if (!ReferenceEquals(_background, value)) { _background = value; OnPropertyChanged(nameof(Background)); } }
        }

        public Brush BorderBrush
        {
            get => _borderBrush;
            private set { if (!ReferenceEquals(_borderBrush, value)) { _borderBrush = value; OnPropertyChanged(nameof(BorderBrush)); } }
        }

        public Thickness BorderThickness
        {
            get => _borderThickness;
            private set { if (_borderThickness != value) { _borderThickness = value; OnPropertyChanged(nameof(BorderThickness)); } }
        }

        public Brush Foreground
        {
            get => _foreground;
            private set { if (!ReferenceEquals(_foreground, value)) { _foreground = value; OnPropertyChanged(nameof(Foreground)); } }
        }

        public Brush AccentBarBrush
        {
            get => _accentBarBrush;
            private set { if (!ReferenceEquals(_accentBarBrush, value)) { _accentBarBrush = value; OnPropertyChanged(nameof(AccentBarBrush)); } }
        }

        public Visibility AccentBarVisibility
        {
            get => _accentBarVisibility;
            private set { if (_accentBarVisibility != value) { _accentBarVisibility = value; OnPropertyChanged(nameof(AccentBarVisibility)); } }
        }

        public Visibility CheckVisibility
        {
            get => _checkVisibility;
            private set { if (_checkVisibility != value) { _checkVisibility = value; OnPropertyChanged(nameof(CheckVisibility)); } }
        }

        public double CardOpacity
        {
            get => _cardOpacity;
            private set { if (Math.Abs(_cardOpacity - value) > 0.001d) { _cardOpacity = value; OnPropertyChanged(nameof(CardOpacity)); } }
        }

        public Brush ArrowBrush
        {
            get => _arrowBrush;
            private set { if (!ReferenceEquals(_arrowBrush, value)) { _arrowBrush = value; OnPropertyChanged(nameof(ArrowBrush)); } }
        }

        public double ArrowOpacity
        {
            get => _arrowOpacity;
            private set { if (Math.Abs(_arrowOpacity - value) > 0.001d) { _arrowOpacity = value; OnPropertyChanged(nameof(ArrowOpacity)); } }
        }

        public Visibility ChipVisibility => Kind == ChipKind.Press ? Visibility.Visible : Visibility.Collapsed;

        public Visibility BarVisibility => Kind == ChipKind.MeasureBar ? Visibility.Visible : Visibility.Collapsed;

        public Visibility ArrowVisibility => Kind == ChipKind.Press && !_isLast ? Visibility.Visible : Visibility.Collapsed;

        public void SetRole(int localIndex, bool isPreview, bool isHistory)
        {
            LocalIndex = localIndex;
            IsPreview = isPreview;
            IsHistory = isHistory;
            if (isHistory)
            {
                ApplySatisfied();
            }
            else if (isPreview)
            {
                ApplyPreview();
            }
            else
            {
                ApplyUpcoming();
            }
        }

        public void ApplyUpcoming()
        {
            Background = ChipUpcomingBgBrush;
            BorderBrush = ChipUpcomingBorderBrush;
            BorderThickness = ChipNormalBorderThickness;
            Foreground = ChipUpcomingTextBrush;
            AccentBarBrush = BlueBrightBrush;
            AccentBarVisibility = Visibility.Collapsed;
            CheckVisibility = Visibility.Collapsed;
            CardOpacity = 0.88;
            ArrowBrush = ArrowUpcomingBrush;
            ArrowOpacity = 0.72;
        }

        public void ApplyPreview()
        {
            Background = ChipPreviewBgBrush;
            BorderBrush = ChipPreviewBorderBrush;
            BorderThickness = ChipNormalBorderThickness;
            Foreground = ChipPreviewTextBrush;
            AccentBarBrush = BlueBrightBrush;
            AccentBarVisibility = Visibility.Collapsed;
            CheckVisibility = Visibility.Collapsed;
            CardOpacity = 0.68;
            ArrowBrush = ArrowUpcomingBrush;
            ArrowOpacity = 0.45;
        }

        public void ApplyActive(bool hasPartialChordHit)
        {
            Background = hasPartialChordHit ? ChipChordBgBrush : ChipActiveBgBrush;
            BorderBrush = hasPartialChordHit ? ChipChordBorderBrush : ChipActiveBorderBrush;
            BorderThickness = ChipActiveBorderThickness;
            Foreground = hasPartialChordHit ? ChipChordTextBrush : ChipActiveTextBrush;
            AccentBarBrush = hasPartialChordHit ? BlueChordBrush : BlueBrightBrush;
            AccentBarVisibility = Visibility.Visible;
            CheckVisibility = Visibility.Collapsed;
            CardOpacity = 1.0;
            ArrowBrush = hasPartialChordHit ? BlueChordBrush : BlueBrightBrush;
            ArrowOpacity = 0.95;
        }

        public void ApplySatisfied()
        {
            Background = ChipSatisfiedBgBrush;
            BorderBrush = ChipSatisfiedBorderBrush;
            BorderThickness = ChipNormalBorderThickness;
            Foreground = ChipSatisfiedTextBrush;
            AccentBarBrush = BlueSteelBrush;
            AccentBarVisibility = Visibility.Collapsed;
            CheckVisibility = Visibility.Visible;
            CardOpacity = 0.96;
            ArrowBrush = BlueSteelBrush;
            ArrowOpacity = 0.92;
        }

        public void ApplyError()
        {
            Background = ChipErrorBgBrush;
            BorderBrush = ChipErrorBorderBrush;
            BorderThickness = ChipActiveBorderThickness;
            Foreground = ChipErrorTextBrush;
            AccentBarBrush = RedErrorBrush;
            AccentBarVisibility = Visibility.Collapsed;
            CheckVisibility = Visibility.Collapsed;
            CardOpacity = 1.0;
            ArrowBrush = RedErrorBrush;
            ArrowOpacity = 0.90;
        }

        public static ChipVisual CreatePress(
            string text,
            double pixelsPerDip,
            int localIndex,
            bool isPreview,
            int globalIndex = -1,
            bool isHistory = false)
        {
            var boxWidth = MusicChipMetrics.MeasurePressBoxWidth(text, pixelsPerDip);
            var chip = new ChipVisual
            {
                Kind = ChipKind.Press,
                Text = text,
                GlobalIndex = globalIndex,
                FontSize = MusicChipMetrics.GetPressFontSize(text),
                BoxWidth = boxWidth,
                VisualWidth = boxWidth + MusicChipMetrics.ArrowSlotWidth
            };
            chip.SetRole(localIndex, isPreview, isHistory);
            return chip;
        }

        public static ChipVisual CreateMeasureBar(int measureIndex)
        {
            return new ChipVisual
            {
                Kind = ChipKind.MeasureBar,
                MeasureIndex = measureIndex,
                VisualWidth = MusicChipMetrics.MeasureBarWidth
            };
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    private enum ChipKind
    {
        Press,
        MeasureBar
    }

    private sealed class EntryAnimation(
        long startedAt,
        double durationMs,
        List<EntryTransformTrack> transforms,
        double notationFrom)
    {
        public long StartedAt { get; } = startedAt;
        public double DurationMs { get; } = durationMs;
        public List<EntryTransformTrack> Transforms { get; } = transforms;
        public double NotationFrom { get; } = notationFrom;
    }

    private sealed record EntryTransformTrack(TranslateTransform Transform, double From);

    private sealed class SlideTrack(Action<double> apply, double from, double to)
    {
        public Action<double> Apply { get; } = apply;
        public double From { get; } = from;
        public double To { get; } = to;
    }
}
