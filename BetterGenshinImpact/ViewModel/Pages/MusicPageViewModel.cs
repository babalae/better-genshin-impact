using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Script;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Music.Model;
using BetterGenshinImpact.GameTask.Music.Pitch;
using BetterGenshinImpact.GameTask.Music.Service;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.View;
using BetterGenshinImpact.View.Controls;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Violeta.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.ViewModel.Pages;

public partial class MusicPageViewModel : ViewModel
{
    private readonly IMusicLibraryService _libraryService;
    private readonly IMusicCoverService _coverService;
    private readonly IMusicPlaybackService _playbackService;
    private readonly IInstrumentProfileService _profileService;
    private readonly IMusicScoreCompiler _scoreCompiler;
    private readonly IMusicStateStore _stateStore;
    private readonly ISnackbarService _snackbarService;
    private readonly GameRuntimeService _gameRuntimeService;
    private readonly ILogger<MusicPageViewModel> _logger = App.GetLogger<MusicPageViewModel>();
    private CancellationTokenSource? _refreshCancellationTokenSource;
    private CancellationTokenSource? _coverLoadCancellationTokenSource;
    private Task? _sessionTask;
    private IReadOnlyList<PerformanceScore> _activePlaybackQueue = [];
    private MusicGuidedSession? _guidedSession;
    private MusicGuidedWindow? _guidedWindow;
    private InstrumentProfile? _lastPitchedInstrumentProfile;
    private bool _isLoading;
    private bool _isUpdatingSelection;
    private bool _isSeeking;
    private bool _isInitialized;
    private string _lastSavedPlaybackPath = string.Empty;
    private long _lastSavedPlaybackSecond = -1;
    private int _autoPickSuppressionCount;
    private bool _autoPickOriginalEnabled;
    private bool _guidedAutoPickSuppressed;
    private Task? _lastRecordedSessionTask;
    private int _lastRecordedQueueIndex = -1;

    public MusicPageViewModel(
        IMusicLibraryService libraryService,
        IMusicCoverService coverService,
        IMusicPlaybackService playbackService,
        IInstrumentProfileService profileService,
        IMusicScoreCompiler scoreCompiler,
        IMusicStateStore stateStore,
        IConfigService configService,
        ISnackbarService snackbarService,
        GameRuntimeService gameRuntimeService)
    {
        _libraryService = libraryService;
        _coverService = coverService;
        _playbackService = playbackService;
        _profileService = profileService;
        _scoreCompiler = scoreCompiler;
        _stateStore = stateStore;
        _snackbarService = snackbarService;
        _gameRuntimeService = gameRuntimeService;
        Config = configService.Get();
        MusicFolderDisplayText = string.IsNullOrWhiteSpace(Config.MusicConfig.MusicFolder)
            ? "尚未选择曲谱目录"
            : GetFolderDisplayName(Config.MusicConfig.MusicFolder);
        MusicFolderHistory = new ObservableCollection<MusicFolderHistoryItem>(
            _stateStore.State.MusicFolderHistory
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(x => new MusicFolderHistoryItem(x)));
        if (!string.IsNullOrWhiteSpace(Config.MusicConfig.MusicFolder))
        {
            AddMusicFolderToHistory(Config.MusicConfig.MusicFolder);
            SelectedMusicFolder = Config.MusicConfig.MusicFolder;
        }

        _showFavoritesOnly = _stateStore.State.FavoritesOnly;
        _selectedSortOption = SortOptions.FirstOrDefault(x =>
                                  string.Equals(x.Key, _stateStore.State.SortMode, StringComparison.OrdinalIgnoreCase))
                              ?? SortOptions[0];

        MusicItemsView = CollectionViewSource.GetDefaultView(MusicItems);
        MusicItemsView.Filter = FilterMusicItem;
        ApplyMusicSort();
        MusicItems.CollectionChanged += OnMusicItemsCollectionChanged;

        Profiles = profileService.Profiles;
        RefreshAvailableProfiles();
        MappingModes = new ObservableCollection<InstrumentMappingMode>(
            Enum.GetValues<InstrumentMappingMode>());
        UseBackgroundInput = Config.MusicConfig.InputMode != nameof(MusicInputMode.ForegroundSendInput);
        PlaybackMode = Config.MusicConfig.PlaybackMode switch
        {
            nameof(MusicPlaybackMode.SingleLoop) => MusicPlaybackMode.SingleLoop,
            nameof(MusicPlaybackMode.Shuffle) => MusicPlaybackMode.Shuffle,
            _ => MusicPlaybackMode.Sequential
        };
        IsGuidedPlayMode = string.Equals(Config.MusicConfig.PlayMode, MusicPlayModeNames.Guided,
            StringComparison.OrdinalIgnoreCase);

        _libraryService.FilesChanged += OnLibraryFilesChanged;
        _libraryService.ScoreParseFailed += OnScoreParseFailed;
        _playbackService.SnapshotChanged += OnPlaybackSnapshotChanged;
        _gameRuntimeService.Stopped += OnGameRuntimeStopped;
        if (Application.Current != null)
        {
            Application.Current.Exit += OnApplicationExit;
        }
    }

    private void OnApplicationExit(object? sender, ExitEventArgs e)
    {
        StopGuidedSession("应用退出");
        _playbackService.Stop();
        RestoreAutoPickSuppressionImmediately();
    }

    private void OnGameRuntimeStopped(object? sender, EventArgs e)
    {
        if (_guidedSession == null && _guidedWindow == null && !IsGuidedPlaying)
        {
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => StopGuidedSession("截图器已停止"));
            return;
        }

        StopGuidedSession("截图器已停止");
    }

    public AllConfig Config { get; }

    public ObservableCollection<PerformanceScore> MusicItems { get; } = [];

    public ICollectionView MusicItemsView { get; }

    public ObservableCollection<InstrumentProfile> Profiles { get; }

    /// <summary>当前曲目可选的乐器档案：音高曲谱只列音高乐器，MIDI 等键盘类曲谱保留鼓类档案。</summary>
    public ObservableCollection<InstrumentProfile> AvailableProfiles { get; } = [];

    public ObservableCollection<InstrumentMappingMode> MappingModes { get; }

    public ObservableCollection<MusicFolderHistoryItem> MusicFolderHistory { get; }

    public ObservableCollection<string> FormatFilters { get; } = ["全部格式"];

    public ObservableCollection<string> InstrumentFilters { get; } = ["全部乐器"];

    public IReadOnlyList<MusicSortOption> SortOptions { get; } =
    [
        new MusicSortOption(MusicSortMode.FavoriteFirst, nameof(MusicSortMode.FavoriteFirst), "收藏优先"),
        new MusicSortOption(MusicSortMode.RecentlyPlayed, nameof(MusicSortMode.RecentlyPlayed), "最近演奏"),
        new MusicSortOption(MusicSortMode.MostPlayed, nameof(MusicSortMode.MostPlayed), "演奏最多"),
        new MusicSortOption(MusicSortMode.Name, nameof(MusicSortMode.Name), "默认名称")
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoritesFilterAppearance))]
    [NotifyPropertyChangedFor(nameof(FavoritesFilterButtonText))]
    [NotifyPropertyChangedFor(nameof(EmptyFilterMessage))]
    private bool _showFavoritesOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoritesFilterButtonText))]
    private int _favoriteCount;

    [ObservableProperty]
    private MusicSortOption _selectedSortOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmptyFilteredView))]
    private bool _hasVisibleMusicItems;

    [ObservableProperty]
    private PerformanceScore? _selectedMusicItem;

    [ObservableProperty]
    private PerformanceScore? _currentMusicItem;

    [ObservableProperty]
    private InstrumentProfile? _selectedInstrumentProfile;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _selectedFormatFilter = "全部格式";

    [ObservableProperty]
    private string _selectedInstrumentFilter = "全部乐器";

    [ObservableProperty]
    private string? _selectedMusicFolder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InputModeDisplayText))]
    [NotifyPropertyChangedFor(nameof(InputModeToolTip))]
    private bool _useBackgroundInput = true;

    /// <summary>true = 练习模式，false = 自动演奏</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayModeDisplayText))]
    private bool _isGuidedPlayMode;

    /// <summary>练习模式进行中（用于界面上显示进度）</summary>
    [ObservableProperty]
    private bool _isGuidedPlaying;

    /// <summary>练习进度文本，例如「第 2 / 12 段」</summary>
    [ObservableProperty]
    private string _guidedStatusText = string.Empty;

    public string PlayModeDisplayText => IsGuidedPlayMode ? "练习模式" : "自动演奏";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlaybackModeSymbol))]
    [NotifyPropertyChangedFor(nameof(PlaybackModeToolTip))]
    private MusicPlaybackMode _playbackMode;

    [ObservableProperty]
    private int _transpose;

    [ObservableProperty]
    private double _currentPositionMilliseconds;

    [ObservableProperty]
    private double _totalDurationMilliseconds = 1;

    [ObservableProperty]
    private string _currentTimeText = "00:00";

    [ObservableProperty]
    private string _totalTimeText = "00:00";

    [ObservableProperty]
    private string _currentTrackName = "未播放";

    [ObservableProperty]
    private bool _isPlaying;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private bool _isRefreshing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmptyFilteredView))]
    private bool _hasMusicItems;

    public bool IsEmptyFilteredView => HasMusicItems && !HasVisibleMusicItems;

    public ControlAppearance FavoritesFilterAppearance => ShowFavoritesOnly
        ? ControlAppearance.Primary
        : ControlAppearance.Secondary;

    public string FavoritesFilterButtonText => FavoriteCount > 0
        ? $"仅收藏 ({FavoriteCount})"
        : "仅收藏";

    public string EmptyFilterMessage => ShowFavoritesOnly
        ? "还没有收藏曲目，点击曲目右侧星标即可收藏置顶。"
        : "没有符合当前筛选条件的曲目。";

    [ObservableProperty]
    private string _libraryStatusText = "尚未扫描曲谱目录";

    [ObservableProperty]
    private string _lastRefreshText = "等待刷新";

    [ObservableProperty]
    private string _musicFolderDisplayText = "尚未选择曲谱目录";

    public SymbolRegular PlayPauseSymbol => IsPlaying
        ? SymbolRegular.Pause24
        : SymbolRegular.Play24;

    public SymbolRegular PlaybackModeSymbol => PlaybackMode switch
    {
        MusicPlaybackMode.SingleLoop => SymbolRegular.ArrowRepeatAll24,
        MusicPlaybackMode.Shuffle => SymbolRegular.ArrowShuffle24,
        _ => SymbolRegular.ArrowWrap20
    };

    public string PlaybackModeToolTip => $"播放模式：{GetPlaybackModeText(PlaybackMode)}（点击切换）";

    public string InputModeDisplayText => UseBackgroundInput ? "后台" : "前台";

    public string InputModeToolTip => UseBackgroundInput
        ? "后台 PostMessage：会继续向已关联的游戏窗口发键。"
        : "前台 SendInput：游戏需要保持前台。";

    partial void OnIsPlayingChanged(bool value)
    {
        OnPropertyChanged(nameof(PlayPauseSymbol));
    }

    public override Task OnNavigatedToAsync()
    {
        return InitializeAsync();
    }

    public override void OnNavigatedFrom()
    {
        // 离开音乐页时不要留下置顶的覆盖层和键盘钩子。
        StopGuidedSession("已离开音乐页面");
    }

    [RelayCommand]
    private async Task InitializeAsync()
    {
        if (!_isInitialized)
        {
            _isInitialized = true;
            _libraryService.Watch(Config.MusicConfig.MusicFolder);
            // 先让导航完成布局和首帧渲染，再开始读取曲库，避免页面切换看起来卡死。
            await Application.Current.Dispatcher.InvokeAsync(
                static () => { },
                DispatcherPriority.ContextIdle);
            await RefreshLibraryAsync();
        }
    }

    partial void OnSelectedMusicItemChanged(PerformanceScore? value)
    {
        if (value == null)
        {
            return;
        }

        RefreshAvailableProfiles();
        var preferredProfile = string.IsNullOrWhiteSpace(value.OutputProfileName)
            ? _profileService.Find(value.Instrument)
            : _profileService.Find(value.OutputProfileName);
        if (value.IsPitchScore && !preferredProfile.IsPitched)
        {
            preferredProfile = _profileService.Find(value.Instrument);
            if (!preferredProfile.IsPitched)
            {
                preferredProfile = _profileService.StandardProfile;
            }
        }
        _isUpdatingSelection = true;
        SelectedInstrumentProfile = preferredProfile;
        if (preferredProfile.IsPitched)
        {
            _lastPitchedInstrumentProfile = preferredProfile;
        }
        value.OutputProfileName = preferredProfile.Name;
        Transpose = value.Transpose;
        _isUpdatingSelection = false;
        RefreshMapping();
        if (!_isLoading && _playbackService.Snapshot.State == MusicPlaybackState.Stopped)
        {
            CurrentMusicItem = value;
            UpdateStoppedPlaybackDisplay(value, TimeSpan.Zero);
            SavePlaybackState(value, TimeSpan.Zero, true);
        }
    }

    partial void OnSelectedInstrumentProfileChanged(InstrumentProfile? value)
    {
        if (_isUpdatingSelection || value == null || SelectedMusicItem == null)
        {
            return;
        }

        if (SelectedMusicItem.IsPitchScore && !value.IsPitched)
        {
            var fallback = _lastPitchedInstrumentProfile is { IsPitched: true }
                ? _lastPitchedInstrumentProfile
                : _profileService.StandardProfile;
            _isUpdatingSelection = true;
            SelectedInstrumentProfile = fallback;
            _isUpdatingSelection = false;
            _snackbarService.Show(
                "该乐器不能演奏音高曲谱",
                $"“{value.Name}”不是音高乐器，仅可用于标准 MIDI 等键盘类曲谱。",
                ControlAppearance.Danger,
                null,
                TimeSpan.FromSeconds(3));
            return;
        }

        if (value.IsPitched)
        {
            _lastPitchedInstrumentProfile = value;
        }
        SelectedMusicItem.OutputProfileName = value.Name;
        Config.MusicConfig.SelectedInstrumentProfile = value.Name;
        SaveSelectedPreference();
        RefreshMapping();
    }

    partial void OnTransposeChanged(int value)
    {
        if (_isUpdatingSelection || SelectedMusicItem == null)
        {
            return;
        }

        SelectedMusicItem.Transpose = Math.Clamp(value, -24, 24);
        SaveSelectedPreference();
        RefreshMapping();
    }

    partial void OnCurrentPositionMillisecondsChanged(double value)
    {
        if (!_isSeeking)
        {
            return;
        }

        var milliseconds = Math.Clamp(value, 0, TotalDurationMilliseconds);
        CurrentTimeText = FormatTime(TimeSpan.FromMilliseconds(milliseconds));
    }

    partial void OnSearchTextChanged(string value)
    {
        RefreshLibraryView();
    }

    partial void OnSelectedFormatFilterChanged(string value)
    {
        RefreshLibraryView();
    }

    partial void OnSelectedInstrumentFilterChanged(string value)
    {
        RefreshLibraryView();
    }

    partial void OnShowFavoritesOnlyChanged(bool value)
    {
        _stateStore.State.FavoritesOnly = value;
        _stateStore.Save();
        RefreshLibraryView();
        if (value
            && _playbackService.Snapshot.State == MusicPlaybackState.Stopped
            && !IsGuidedPlaying
            && (SelectedMusicItem == null || !SelectedMusicItem.IsFavorite))
        {
            var firstFavorite = MusicItemsView.Cast<PerformanceScore>().FirstOrDefault();
            if (firstFavorite != null)
            {
                SelectedMusicItem = firstFavorite;
            }
        }
    }

    partial void OnSelectedSortOptionChanged(MusicSortOption value)
    {
        if (value == null)
        {
            return;
        }

        _stateStore.State.SortMode = value.Key;
        _stateStore.Save();
        ApplyMusicSort();
    }

    [RelayCommand]
    private void ToggleFavoritesOnly()
    {
        ShowFavoritesOnly = !ShowFavoritesOnly;
    }

    [RelayCommand]
    private void ToggleFavorite(PerformanceScore? score)
    {
        if (score == null)
        {
            return;
        }

        score.IsFavorite = !score.IsFavorite;
        SavePreference(score);
        _stateStore.Save();
        UpdateFavoriteCount();
        RefreshLibraryView();

        if (ShowFavoritesOnly && !score.IsFavorite && ReferenceEquals(SelectedMusicItem, score))
        {
            var nextVisible = MusicItemsView.Cast<PerformanceScore>().FirstOrDefault();
            if (nextVisible != null)
            {
                SelectedMusicItem = nextVisible;
            }
        }
    }

    partial void OnUseBackgroundInputChanged(bool value)
    {
        Config.MusicConfig.InputMode = GetInputMode().ToString();
    }

    partial void OnPlaybackModeChanged(MusicPlaybackMode value)
    {
        Config.MusicConfig.PlaybackMode = value.ToString();
        _playbackService.SetPlaybackMode(value);
    }

    partial void OnIsGuidedPlayModeChanged(bool value)
    {
        Config.MusicConfig.PlayMode = value ? MusicPlayModeNames.Guided : MusicPlayModeNames.Auto;

        // 切模式时把另一条通路停下来，避免「自动演奏」和「练习模式」同时跑。
        if (value)
        {
            _playbackService.Stop();
        }
        else if (IsGuidedPlaying)
        {
            StopGuidedSession("已切换到自动演奏");
        }
    }

    [RelayCommand]
    private void CyclePlaybackMode()
    {
        PlaybackMode = PlaybackMode switch
        {
            MusicPlaybackMode.Sequential => MusicPlaybackMode.SingleLoop,
            MusicPlaybackMode.SingleLoop => MusicPlaybackMode.Shuffle,
            _ => MusicPlaybackMode.Sequential
        };
    }

    [RelayCommand]
    private async Task ChooseFolderAsync()
    {
        var dialog = new OpenFolderDialog
        {
            Description = "选择曲谱根目录",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(Config.MusicConfig.MusicFolder)
                ? Config.MusicConfig.MusicFolder
                : string.Empty
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        await SelectMusicFolderAsync(dialog.SelectedPath);
    }

    [RelayCommand]
    private async Task SelectMusicFolderAsync(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        if (!Directory.Exists(folder))
        {
            _snackbarService.Show(
                "曲谱目录不可用",
                "该历史目录不存在或当前无法访问。",
                ControlAppearance.Caution,
                null,
                TimeSpan.FromSeconds(3));
            return;
        }

        var normalizedFolder = Path.GetFullPath(folder);
        if (string.Equals(
                Config.MusicConfig.MusicFolder,
                normalizedFolder,
                StringComparison.OrdinalIgnoreCase))
        {
            SelectedMusicFolder = normalizedFolder;
            return;
        }

        if (!string.Equals(
                Config.MusicConfig.MusicFolder,
                normalizedFolder,
                StringComparison.OrdinalIgnoreCase))
        {
            _playbackService.Stop();
        }

        AddMusicFolderToHistory(normalizedFolder);
        SelectedMusicFolder = normalizedFolder;
        Config.MusicConfig.MusicFolder = normalizedFolder;
        MusicFolderDisplayText = GetFolderDisplayName(normalizedFolder);
        _libraryService.Watch(normalizedFolder);
        await RefreshLibraryAsync();
    }

    [RelayCommand]
    private async Task DeleteMusicFolderAsync(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        var historyItem = MusicFolderHistory.FirstOrDefault(x =>
            string.Equals(x.FullPath, folder, StringComparison.OrdinalIgnoreCase));
        if (historyItem == null)
        {
            return;
        }

        MusicFolderHistory.Remove(historyItem);
        SaveMusicFolderHistory();
        if (!string.Equals(
                Config.MusicConfig.MusicFolder,
                historyItem.FullPath,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var nextFolder = MusicFolderHistory.FirstOrDefault(x => Directory.Exists(x.FullPath))?.FullPath;
        if (nextFolder != null)
        {
            await SelectMusicFolderAsync(nextFolder);
            return;
        }

        _playbackService.Stop();
        SelectedMusicFolder = null;
        Config.MusicConfig.MusicFolder = string.Empty;
        MusicFolderDisplayText = "尚未选择曲谱目录";
        _libraryService.Watch(string.Empty);
        await RefreshLibraryAsync();
    }

    [RelayCommand]
    private async Task DeleteMusicItemAsync(PerformanceScore? musicItem)
    {
        if (musicItem == null || string.IsNullOrWhiteSpace(musicItem.FullPath))
        {
            return;
        }

        var fullPath = musicItem.FullPath;
        if (!IsPathWithinMusicFolder(fullPath, Config.MusicConfig.MusicFolder)
            || IsInternalMusicDataFile(fullPath))
        {
            _snackbarService.Show(
                "无法删除",
                "仅支持删除当前曲谱目录内的曲谱文件。",
                ControlAppearance.Danger,
                null,
                TimeSpan.FromSeconds(4));
            return;
        }

        var displayFile = string.IsNullOrWhiteSpace(musicItem.RelativePath)
            ? Path.GetFileName(fullPath)
            : musicItem.RelativePath;
        var confirm = await ThemedMessageBox.QuestionAsync(
            $"确定将曲谱「{musicItem.DisplayTitle}」移入回收站吗？\n\n文件：{displayFile}",
            "删除曲谱",
            System.Windows.MessageBoxButton.OKCancel,
            System.Windows.MessageBoxResult.Cancel);
        if (confirm != System.Windows.MessageBoxResult.OK)
        {
            return;
        }

        var isCurrentTrack = string.Equals(
            CurrentMusicItem?.FullPath,
            fullPath,
            StringComparison.OrdinalIgnoreCase);
        var isSelectedTrack = ReferenceEquals(SelectedMusicItem, musicItem)
            || string.Equals(SelectedMusicItem?.FullPath, fullPath, StringComparison.OrdinalIgnoreCase);

        if (IsGuidedPlaying && isCurrentTrack)
        {
            StopGuidedSession("当前曲谱已被删除");
        }

        if (_playbackService.Snapshot.State != MusicPlaybackState.Stopped && isCurrentTrack)
        {
            var currentSession = _sessionTask;
            _playbackService.Stop();
            if (currentSession != null)
            {
                await ObserveSessionAsync(currentSession);
            }

            // 等待停止播放时 PublishSnapshot 排入的 UI 回调执行完，避免后续覆盖复位后的底部显示。
            if (Application.Current?.Dispatcher is { } dispatcher)
            {
                await dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Normal);
            }
        }

        try
        {
            if (File.Exists(fullPath))
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                    fullPath,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
                    Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (FileNotFoundException)
        {
            // 文件已不存在，继续清理列表与状态
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "将曲谱移入回收站失败：{Path}", fullPath);
            _snackbarService.Show(
                "删除失败",
                $"无法删除「{musicItem.DisplayTitle}」：{e.Message}",
                ControlAppearance.Danger,
                null,
                TimeSpan.FromSeconds(4));
            return;
        }

        _stateStore.State.Items.Remove(musicItem.RelativePath);
        if (string.Equals(_stateStore.State.CurrentTrackFullPath, fullPath, StringComparison.OrdinalIgnoreCase))
        {
            _stateStore.State.CurrentTrackFullPath = string.Empty;
            _stateStore.State.CurrentPositionMilliseconds = 0;
            _lastSavedPlaybackPath = string.Empty;
            _lastSavedPlaybackSecond = -1;
        }

        _stateStore.Save();

        var visibleItems = MusicItemsView.Cast<PerformanceScore>().ToList();
        var visibleIndex = visibleItems.FindIndex(x =>
            ReferenceEquals(x, musicItem)
            || string.Equals(x.FullPath, fullPath, StringComparison.OrdinalIgnoreCase));

        _isLoading = true;
        try
        {
            var itemToRemove = MusicItems.FirstOrDefault(x =>
                ReferenceEquals(x, musicItem)
                || string.Equals(x.FullPath, fullPath, StringComparison.OrdinalIgnoreCase));
            if (itemToRemove != null)
            {
                MusicItems.Remove(itemToRemove);
            }

            RebuildFilters();
            UpdateFavoriteCount();

            if (isSelectedTrack)
            {
                var remainingVisible = MusicItemsView.Cast<PerformanceScore>().ToList();
                if (remainingVisible.Count > 0 && visibleIndex >= 0)
                {
                    SelectedMusicItem = remainingVisible[Math.Min(visibleIndex, remainingVisible.Count - 1)];
                }
                else
                {
                    SelectedMusicItem = remainingVisible.FirstOrDefault() ?? MusicItems.FirstOrDefault();
                }
            }

            if (_playbackService.Snapshot.State == MusicPlaybackState.Stopped && !IsGuidedPlaying)
            {
                RestorePlaybackState();
            }

            var playableCount = MusicItems.Count(x => x.IsValid);
            LibraryStatusText = Directory.Exists(Config.MusicConfig.MusicFolder)
                ? $"已载入 {MusicItems.Count} 首曲目，其中 {playableCount} 首可播放"
                : "尚未选择有效的曲谱目录";
        }
        finally
        {
            _isLoading = false;
        }

        _snackbarService.Show(
            "已移入回收站",
            $"已将「{musicItem.DisplayTitle}」移入回收站",
            ControlAppearance.Success,
            null,
            TimeSpan.FromSeconds(2));
    }

    internal static bool IsPathWithinMusicFolder(string filePath, string? rootFolder)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(rootFolder))
        {
            return false;
        }

        try
        {
            var normalizedFile = Path.GetFullPath(filePath);
            var normalizedRoot = Path.GetFullPath(rootFolder);
            if (!Path.EndsInDirectorySeparator(normalizedRoot))
            {
                normalizedRoot += Path.DirectorySeparatorChar;
            }

            return normalizedFile.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    internal static bool IsInternalMusicDataFile(string filePath)
    {
        try
        {
            var fullPath = Path.GetFullPath(filePath);
            return string.Equals(fullPath, Path.GetFullPath(Global.Absolute(@"User\Music\music-state.json")), StringComparison.OrdinalIgnoreCase)
                || string.Equals(fullPath, Path.GetFullPath(Global.Absolute(@"User\Music\instrument-profiles.json")), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (!Directory.Exists(Config.MusicConfig.MusicFolder))
        {
            _snackbarService.Show(
                "曲谱目录不可用",
                "请先选择一个有效的曲谱目录。",
                ControlAppearance.Caution,
                null,
                TimeSpan.FromSeconds(3));
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", Config.MusicConfig.MusicFolder)
        {
            UseShellExecute = true
        });
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        _libraryService.Watch(Config.MusicConfig.MusicFolder);
        await RefreshLibraryAsync();
    }

    [RelayCommand]
    private void OpenSettings()
    {
        var window = new MusicSettingsWindow(this)
        {
            Owner = Application.Current.MainWindow
        };
        window.ShowDialog();
    }

    [RelayCommand]
    private void PlayPause()
    {
        if (IsGuidedPlayMode)
        {
            if (IsGuidedPlaying)
            {
                StopGuidedSession("已停止练习模式");
                return;
            }

            StartGuidedSessionAsync(SelectedMusicItem);
            return;
        }

        var snapshot = _playbackService.Snapshot;
        if (snapshot.State == MusicPlaybackState.Playing)
        {
            _playbackService.Pause();
            return;
        }

        if (snapshot.State == MusicPlaybackState.Paused)
        {
            _playbackService.Resume();
            return;
        }

        StartPlaybackSession();
    }

    [RelayCommand]
    private async Task PlaySelectedAsync(PerformanceScore? musicItem)
    {
        if (musicItem is not { IsValid: true })
        {
            _snackbarService.Show(
                "无法播放",
                musicItem?.Error ?? "请选择一首有效曲谱。",
                ControlAppearance.Danger,
                null,
                TimeSpan.FromSeconds(4));
            return;
        }

        if (IsGuidedPlayMode)
        {
            SelectedMusicItem = musicItem;
            StartGuidedSessionAsync(musicItem);
            return;
        }

        var currentSession = _sessionTask;
        if (_playbackService.Snapshot.State != MusicPlaybackState.Stopped)
        {
            _playbackService.Stop();
            if (currentSession != null)
            {
                await ObserveSessionAsync(currentSession);
            }
        }

        SelectedMusicItem = musicItem;
        StartPlaybackSession(false);
    }

    [RelayCommand]
    private void Stop()
    {
        if (IsGuidedPlaying)
        {
            StopGuidedSession("已停止练习模式");
        }

        _playbackService.Stop();
        if (SelectedMusicItem != null)
        {
            UpdateStoppedPlaybackDisplay(SelectedMusicItem, TimeSpan.Zero);
            SavePlaybackState(SelectedMusicItem, TimeSpan.Zero, true);
        }
    }

    [RelayCommand]
    private void Next()
    {
        if (IsGuidedPlaying)
        {
            StopGuidedSession("已切换到下一首");
        }

        _playbackService.Next();
    }

    [RelayCommand]
    private void Previous()
    {
        if (IsGuidedPlaying)
        {
            StopGuidedSession("已切换到上一首");
        }

        _playbackService.Previous();
    }

    [RelayCommand]
    private void BeginSeek()
    {
        _isSeeking = true;
    }

    [RelayCommand]
    private void Seek(double milliseconds)
    {
        var position = TimeSpan.FromMilliseconds(
            Math.Clamp(milliseconds, 0, TotalDurationMilliseconds));
        if (_playbackService.Snapshot.State == MusicPlaybackState.Stopped)
        {
            var score = CurrentMusicItem ?? SelectedMusicItem;
            if (score != null)
            {
                UpdateStoppedPlaybackDisplay(score, position);
                SavePlaybackState(score, position, true);
            }
        }
        else
        {
            _playbackService.Seek(position);
        }

        _isSeeking = false;
    }

    [RelayCommand]
    private void RefreshMapping()
    {
        if (SelectedMusicItem == null || SelectedInstrumentProfile == null)
        {
            return;
        }

        try
        {
            ApplyCompiled(SelectedMusicItem, _scoreCompiler.Compile(SelectedMusicItem, SelectedInstrumentProfile, Transpose));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "映射曲谱失败：{TrackName}", SelectedMusicItem.DisplayTitle);
            ApplyCompiled(SelectedMusicItem, new CompiledScore
            {
                Diagnostics = [new PitchDiagnostic("warning", "compile-error", ex.Message)]
            });
        }
    }

    /// <summary>把本次编译结果写入曲谱的展示状态（列表比例、诊断文本）。</summary>
    private void ApplyCompiled(PerformanceScore score, CompiledScore compiled)
    {
        score.MappedNoteCount = score.IsMidi ? compiled.MappedNoteCount : 0;
        if (score.IsMidi)
        {
            foreach (var track in score.Tracks)
            {
                track.MappedNoteCount = compiled.TrackMappedNoteCounts.GetValueOrDefault(track.Index);
            }
        }
        score.Diagnostics = compiled.Diagnostics;
        score.RefreshPlayableRatio();
        foreach (var diagnostic in compiled.Diagnostics)
        {
            _logger.LogWarning("曲谱 {TrackName} 适配提示 [{Code}]：{Message}",
                score.DisplayTitle, diagnostic.Code, diagnostic.Message);
        }
    }

    private void RefreshAvailableProfiles()
    {
        AvailableProfiles.Clear();
        var pitchOnly = SelectedMusicItem?.IsPitchScore == true;
        foreach (var profile in Profiles)
        {
            if (!pitchOnly || profile.IsPitched)
            {
                AvailableProfiles.Add(profile);
            }
        }
    }

    [RelayCommand]
    private void UpdateTrackSelection()
    {
        RefreshMapping();
        SaveSelectedPreference();
    }

    [RelayCommand]
    private void SaveProfiles()
    {
        _profileService.Save();
        RefreshMapping();
        _snackbarService.Show(
            "乐器档案已保存",
            "新的音高映射将在下次开始曲目时生效。",
            ControlAppearance.Success,
            null,
            TimeSpan.FromSeconds(2));
    }

    private async Task RefreshLibraryAsync()
    {
        Volatile.Read(ref _coverLoadCancellationTokenSource)?.Cancel();
        var refreshCancellationTokenSource = new CancellationTokenSource();
        var previousRefresh = Interlocked.Exchange(
            ref _refreshCancellationTokenSource,
            refreshCancellationTokenSource);
        previousRefresh?.Cancel();
        var cancellationToken = refreshCancellationTokenSource.Token;

        IsRefreshing = true;
        LibraryStatusText = "正在扫描曲谱目录…";
        try
        {
            var scores = await _libraryService.ScanAsync(Config.MusicConfig.MusicFolder, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            _isLoading = true;
            var selectedPath = SelectedMusicItem?.FullPath;
            if (string.IsNullOrWhiteSpace(selectedPath))
            {
                selectedPath = _stateStore.State.CurrentTrackFullPath;
            }

            MusicItems.Clear();
            foreach (var score in scores)
            {
                if (string.IsNullOrWhiteSpace(score.OutputProfileName))
                {
                    score.OutputProfileName = _profileService.Find(score.Instrument).Name;
                }

                MusicItems.Add(score);
            }

            RebuildFilters();
            UpdateFavoriteCount();
            SelectedMusicItem = MusicItems.FirstOrDefault(x =>
                                    string.Equals(x.FullPath, selectedPath, StringComparison.OrdinalIgnoreCase))
                                ?? MusicItemsView.Cast<PerformanceScore>().FirstOrDefault()
                                ?? MusicItems.FirstOrDefault();
            if (_playbackService.Snapshot.State == MusicPlaybackState.Stopped)
            {
                RestorePlaybackState();
            }

            _isLoading = false;
            StartCoverLoading();

            var playableCount = MusicItems.Count(x => x.IsValid);
            LibraryStatusText = Directory.Exists(Config.MusicConfig.MusicFolder)
                ? $"已载入 {MusicItems.Count} 首曲目，其中 {playableCount} 首可播放"
                : "尚未选择有效的曲谱目录";
            LastRefreshText = $"上次刷新 {DateTime.Now:HH:mm:ss}";
        }
        catch (OperationCanceledException)
        {
            // 新一轮刷新已经接管
        }
        catch (Exception e)
        {
            _logger.LogError(e, "刷新曲库失败：{MusicFolder}", Config.MusicConfig.MusicFolder);
            LibraryStatusText = "刷新失败，请检查曲谱目录";
            _snackbarService.Show(
                "刷新曲库失败",
                e.Message,
                ControlAppearance.Danger,
                null,
                TimeSpan.FromSeconds(4));
        }
        finally
        {
            if (Interlocked.CompareExchange(
                    ref _refreshCancellationTokenSource,
                    null,
                    refreshCancellationTokenSource) == refreshCancellationTokenSource)
            {
                IsRefreshing = false;
            }

            _isLoading = false;
            refreshCancellationTokenSource.Dispose();
        }
    }

    private void StartCoverLoading()
    {
        var coverLoadCancellationTokenSource = new CancellationTokenSource();
        var previous = Interlocked.Exchange(
            ref _coverLoadCancellationTokenSource,
            coverLoadCancellationTokenSource);
        previous?.Cancel();
        _ = LoadCoversAsync([.. MusicItems], coverLoadCancellationTokenSource);
    }

    private async Task LoadCoversAsync(
        IReadOnlyList<PerformanceScore> scores,
        CancellationTokenSource cancellationTokenSource)
    {
        try
        {
            foreach (var score in scores)
            {
                cancellationTokenSource.Token.ThrowIfCancellationRequested();
                score.Artwork = await _coverService.GetCoverAsync(
                    score.DisplayTitle,
                    cancellationTokenSource.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // 新一轮封面加载已经接管
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "加载音乐封面失败");
        }
        finally
        {
            Interlocked.CompareExchange(
                ref _coverLoadCancellationTokenSource,
                null,
                cancellationTokenSource);
            cancellationTokenSource.Dispose();
        }
    }

    private void StartPlaybackSession(bool restoreSavedPosition = true)
    {
        if (IsGuidedPlaying)
        {
            StopGuidedSession("已切换到自动演奏");
        }

        // 播放队列应与用户当前看到的筛选结果保持一致，上一首、下一首和自动续播都使用该快照。
        var visibleItems = MusicItemsView.Cast<PerformanceScore>().ToList();
        if (SelectedMusicItem is { IsValid: false } && visibleItems.Contains(SelectedMusicItem))
        {
            _snackbarService.Show(
                "无法播放",
                SelectedMusicItem.Error ?? "请选择一首有效曲谱。",
                ControlAppearance.Danger,
                null,
                TimeSpan.FromSeconds(4));
            return;
        }

        var queue = visibleItems.Where(x => x.IsValid).ToList();
        var startIndex = ResolvePlaybackStartIndex(queue, SelectedMusicItem);
        if (startIndex < 0)
        {
            _snackbarService.Show(
                "无法播放",
                SelectedMusicItem?.Error ?? "当前筛选列表没有可播放的曲谱。",
                ControlAppearance.Danger,
                null,
                TimeSpan.FromSeconds(4));
            return;
        }

        var startTrack = queue[startIndex];
        if (!ReferenceEquals(SelectedMusicItem, startTrack))
        {
            SelectedMusicItem = startTrack;
        }

        SaveAllPreferences();

        var options = new MusicPlaybackOptions
        {
            InputMode = GetInputMode(),
            PlaybackMode = PlaybackMode,
            Speed = Config.MusicConfig.Speed,
            CustomBpm = Config.MusicConfig.UseCustomBpm
                ? Math.Clamp(Config.MusicConfig.CustomBpm, 1, 1000)
                : null,
            AutoSwitchInstrument = Config.MusicConfig.AutoSwitchInstrument,
            StartPosition = restoreSavedPosition
                ? GetSavedPlaybackPosition(startTrack)
                : TimeSpan.Zero
        };

        _activePlaybackQueue = queue;
        AcquireAutoPickSuppression();
        _sessionTask = RunPlaybackSessionAsync(queue, startIndex, options);
        _ = ObserveSessionAsync(_sessionTask);
    }

    private async Task RunPlaybackSessionAsync(
        IReadOnlyList<PerformanceScore> queue,
        int startIndex,
        MusicPlaybackOptions options)
    {
        try
        {
            await new TaskRunner().RunThreadAsync(
                () => _playbackService.RunPlaylistAsync(
                    queue,
                    startIndex,
                    options,
                    CancellationContext.Instance.Cts.Token));
        }
        finally
        {
            ReleaseAutoPickSuppression();
        }
    }

    private void AcquireAutoPickSuppression()
    {
        if (_autoPickSuppressionCount == 0)
        {
            _autoPickOriginalEnabled = Config.AutoPickConfig.Enabled;
            if (Config.AutoPickConfig.Enabled)
            {
                Config.AutoPickConfig.Enabled = false;
                _logger.LogInformation("开始自动演奏或练习模式，暂时关闭自动拾取。");
            }
        }

        _autoPickSuppressionCount++;
    }

    private void ReleaseAutoPickSuppression()
    {
        if (_autoPickSuppressionCount <= 0)
        {
            return;
        }

        _autoPickSuppressionCount--;
        if (_autoPickSuppressionCount == 0 && Config.AutoPickConfig.Enabled != _autoPickOriginalEnabled)
        {
            Config.AutoPickConfig.Enabled = _autoPickOriginalEnabled;
            _logger.LogInformation("自动演奏或练习模式结束，恢复自动拾取设置：{Enabled}", _autoPickOriginalEnabled);
        }
    }

    private void RestoreAutoPickSuppressionImmediately()
    {
        _guidedAutoPickSuppressed = false;
        if (_autoPickSuppressionCount <= 0)
        {
            return;
        }

        _autoPickSuppressionCount = 0;
        if (Config.AutoPickConfig.Enabled != _autoPickOriginalEnabled)
        {
            Config.AutoPickConfig.Enabled = _autoPickOriginalEnabled;
        }
    }

    private async Task ObserveSessionAsync(Task sessionTask)
    {
        try
        {
            await sessionTask;
        }
        catch (Exception)
        {
            // TaskRunner 已经记录并展示任务异常
        }
    }

    /// <summary>
    /// 开始练习模式：不再自动按键，只在游戏画面上显示每一段的提示圈。
    /// </summary>
    private void StartGuidedSessionAsync(PerformanceScore? musicItem)
    {
        if (musicItem is not { IsValid: true })
        {
            _snackbarService.Show(
                "无法开始练习",
                musicItem?.Error ?? "请选择一首有效曲谱。",
                ControlAppearance.Danger,
                null,
                TimeSpan.FromSeconds(4));
            return;
        }

        StopGuidedSession("已切换到新的曲目");

        SelectedMusicItem = musicItem;
        SaveAllPreferences();

        var profile = _profileService.Find(musicItem.OutputProfileName);
        if (musicItem.IsPitchScore && !profile.IsPitched)
        {
            var rejected = profile;
            profile = _lastPitchedInstrumentProfile is { IsPitched: true }
                ? _lastPitchedInstrumentProfile
                : _profileService.StandardProfile;
            _isUpdatingSelection = true;
            SelectedInstrumentProfile = profile;
            _isUpdatingSelection = false;
            musicItem.OutputProfileName = profile.Name;
            _snackbarService.Show(
                "无法开始练习",
                $"“{rejected.Name}”不是音高乐器，不能用它演奏音高曲谱。",
                ControlAppearance.Danger,
                null,
                TimeSpan.FromSeconds(4));
            return;
        }
        musicItem.OutputProfileName = profile.Name;

        try
        {
            var compiled = _scoreCompiler.Compile(musicItem, profile, Transpose);
            ApplyCompiled(musicItem, compiled);
            var presses = compiled.Chart.Presses;
            if (presses.Count == 0)
            {
                var reason = compiled.Diagnostics.FirstOrDefault()?.Message;
                _snackbarService.Show(
                    "无法开始练习",
                    string.IsNullOrWhiteSpace(reason)
                        ? "这首曲谱在当前乐器下没有任何可弹奏的按键。"
                        : $"这首曲谱在当前乐器下没有任何可弹奏的按键：{reason}",
                    ControlAppearance.Danger,
                    null,
                    TimeSpan.FromSeconds(4));
                return;
            }

            var layoutConfig = Config.MusicConfig.GuidedKeyLayout;
            _guidedWindow = new MusicGuidedWindow();
            // 覆盖层与会话共用同一份键位参数：这样在覆盖层上现场微调（按住 Ctrl + 方向键）
            // 时，窗口改的就是会话正在用的那份配置，改完立刻重画。
            _guidedWindow.KeyLayout = layoutConfig;
            _guidedWindow.NotationMode = Config.MusicConfig.GuidedNotationMode switch
            {
                MusicGuidedNotationModes.Numbered => MusicNotationMode.Numbered,
                MusicGuidedNotationModes.Staff => MusicNotationMode.Staff,
                _ => MusicNotationMode.None
            };
            _guidedWindow.ExitRequested += OnGuidedExitRequested;

            var options = new MusicGuidedSessionOptions
            {
                SegmentSize = Math.Max(1, Config.MusicConfig.GuidedSegmentSize),
                PreviewSize = Math.Max(0, Config.MusicConfig.GuidedPreviewSize),
                NotationNotes = compiled.Chart.NotationNotes,
                OverlayEnabled = Config.MusicConfig.GuidedOverlayEnabled,
                ErrorFlashMilliseconds = Config.MusicConfig.GuidedErrorFlashMilliseconds,
                TrackName = musicItem.DisplayTitle,
                InstrumentName = profile.Name,
                KeyProfile = profile,
                KeyLayout = layoutConfig,
                // 开始前先从游戏画面里把琴键的实际位置量出来（1080P / 2K / 4K 都不用自己配键位参数）
                AutoDetectKeys = Config.MusicConfig.GuidedAutoDetectKeys,
                // 段内必须按从左往右的顺序弹（默认开；关掉则段内任意顺序都算对）
                StrictOrder = Config.MusicConfig.GuidedStrictOrder,
                RollbackMode = Config.MusicConfig.GuidedRollbackMode,
                RollbackNoteCount = Math.Max(1, Config.MusicConfig.GuidedRollbackNoteCount),
                RollbackMeasureCount = Math.Max(1, Config.MusicConfig.GuidedRollbackMeasureCount),
                Overlay = _guidedWindow,
                // 用「按进程判断前台」而不是按窗口句柄：练习模式不要求截图器已经绑定游戏窗口，
                // 玩家切出游戏去聊天时也不会把聊天按键误判成琴键。
                IsGameActive = SystemControl.IsGenshinImpactActiveByProcess,
                Logger = message => _logger.LogInformation("{Message}", message),
                OnSegmentChanged = OnGuidedSegmentChanged,
                OnCompleted = OnGuidedCompleted
            };

            AcquireAutoPickSuppression();
            _guidedAutoPickSuppressed = true;

            // 自动识别琴键位置要截到「演奏界面」，所以先把游戏窗口切到前台再开始：
            // 识别发生在 session.Start() 内部、且在贴覆盖层之前截图（覆盖层也画在游戏画面上，
            // 先贴上去再截图就可能把提示圈一起截进去）。
            // 手动校准过的参数不会再去识别，也就不用为了截图切前台。
            if (Config.MusicConfig.GuidedAutoDetectKeys && !layoutConfig.ManualCalibrated)
            {
                FocusGameWindow();
            }

            var session = new MusicGuidedSession(presses, options);
            if (!session.Start())
            {
                session.Dispose();
                StopGuidedSession("练习启动失败");
                _snackbarService.Show(
                    "无法开始练习",
                    "启动键盘监听失败，请检查是否有其他程序占用了输入。",
                    ControlAppearance.Danger,
                    null,
                    TimeSpan.FromSeconds(4));
                return;
            }

            _guidedSession = session;
            _guidedWindow.Session = session;
            IsGuidedPlaying = true;
            GuidedStatusText = $"第 1 / {session.SegmentCount} 段";

            // 玩家是在 BetterGI 界面上双击曲谱的，不把前台还给游戏，
            // 接下来敲的琴键就全落在 BetterGI 自己的窗口上（游戏收不到，判定却会当成按错）。
            FocusGameWindow();
            TotalDurationMilliseconds = Math.Max(1, compiled.Timeline.Duration.TotalMilliseconds);
            CurrentPositionMilliseconds = 0;
            CurrentTrackName = musicItem.DisplayTitle;
            CurrentMusicItem = musicItem;
            var previewNote = options.PreviewSize > 0 ? $"，后续预览 {options.PreviewSize} 次" : string.Empty;
            RecordTrackPlayed(musicItem);
            _snackbarService.Show(
                "练习模式已开始",
                $"共 {session.SegmentCount} 段，每段 {options.SegmentSize} 次按键{previewNote}；按 Esc 退出。",
                ControlAppearance.Success,
                null,
                TimeSpan.FromSeconds(4));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "启动练习模式失败：{TrackName}", musicItem.DisplayTitle);
            StopGuidedSession("练习启动失败");
            _snackbarService.Show(
                "无法开始练习",
                ex.Message,
                ControlAppearance.Danger,
                null,
                TimeSpan.FromSeconds(4));
        }
    }

    /// <summary>
    /// 练习开始后把前台交还给游戏窗口（覆盖层自己是 WS_EX_NOACTIVATE + 点击穿透的，不会再抢走焦点）。
    /// </summary>
    private void FocusGameWindow()
    {
        try
        {
            var handle = TaskContext.Instance().GameHandle;
            if (handle == IntPtr.Zero)
            {
                handle = SystemControl.FindGenshinImpactHandle();
            }

            if (handle != IntPtr.Zero)
            {
                SystemControl.RestoreWindow(handle);
                return;
            }

            _logger.LogWarning("练习模式：没有找到原神窗口，无法自动切回游戏，请手动点击游戏窗口。");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "练习模式：切回游戏窗口失败。");
        }
    }

    /// <summary>
    /// 练习过程中切换段落：回退或前进时同步主界面上的段号。
    /// </summary>
    private void OnGuidedSegmentChanged(int segmentIndex, int totalSegments)
    {
        void Update()
        {
            if (!IsGuidedPlaying)
            {
                return;
            }

            GuidedStatusText = $"第 {segmentIndex + 1} / {totalSegments} 段";
            CurrentPositionMilliseconds = 0;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            Update();
        }
        else
        {
            dispatcher.BeginInvoke(Update);
        }
    }

    private void OnGuidedCompleted()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            ReleaseGuidedAutoPickSuppression();
        }
        else
        {
            dispatcher.BeginInvoke(ReleaseGuidedAutoPickSuppression);
        }
    }

    private void ReleaseGuidedAutoPickSuppression()
    {
        if (!_guidedAutoPickSuppressed)
        {
            return;
        }

        _guidedAutoPickSuppressed = false;
        ReleaseAutoPickSuppression();
    }

    private void OnGuidedExitRequested()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            StopGuidedSession("已退出练习模式");
        }
        else
        {
            dispatcher.BeginInvoke(() => StopGuidedSession("已退出练习模式"));
        }
    }

    private void StopGuidedSession(string reason)
    {
        var session = _guidedSession;
        if (session != null)
        {
            session.ExitRequested -= OnGuidedExitRequested;
            session.Stop(reason);
            session.Dispose();
            _guidedSession = null;
        }

        if (_guidedWindow != null)
        {
            _guidedWindow.ExitRequested -= OnGuidedExitRequested;
            _guidedWindow.Close();
            _guidedWindow = null;
        }

        ReleaseGuidedAutoPickSuppression();

        IsGuidedPlaying = false;
        GuidedStatusText = string.Empty;
    }

    private bool FilterMusicItem(object item)
    {
        if (item is not PerformanceScore score)
        {
            return false;
        }

        var matchesFavorite = !ShowFavoritesOnly || score.IsFavorite;
        var matchesSearch = string.IsNullOrWhiteSpace(SearchText)
                            || score.DisplayTitle.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
                            || score.Author.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
                            || score.RelativePath.Contains(SearchText, StringComparison.OrdinalIgnoreCase);
        var matchesFormat = string.IsNullOrWhiteSpace(SelectedFormatFilter)
                            || SelectedFormatFilter == "全部格式"
                            || score.FormatName == SelectedFormatFilter;
        var matchesInstrument = string.IsNullOrWhiteSpace(SelectedInstrumentFilter)
                                || SelectedInstrumentFilter == "全部乐器"
                                || score.Instrument.Split(',', StringSplitOptions.TrimEntries)
                                    .Contains(SelectedInstrumentFilter, StringComparer.OrdinalIgnoreCase);
        return matchesFavorite && matchesSearch && matchesFormat && matchesInstrument;
    }

    private void RebuildFilters()
    {
        var selectedFormat = SelectedFormatFilter;
        var selectedInstrument = SelectedInstrumentFilter;

        FormatFilters.Clear();
        FormatFilters.Add("全部格式");
        foreach (var format in MusicItems.Select(x => x.FormatName).Distinct().Order())
        {
            FormatFilters.Add(format);
        }

        InstrumentFilters.Clear();
        InstrumentFilters.Add("全部乐器");
        foreach (var instrument in MusicItems
                     .SelectMany(x => x.Instrument.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .Order())
        {
            InstrumentFilters.Add(instrument);
        }

        SelectedFormatFilter = !string.IsNullOrWhiteSpace(selectedFormat)
                               && FormatFilters.Contains(selectedFormat)
            ? selectedFormat
            : "全部格式";
        SelectedInstrumentFilter = !string.IsNullOrWhiteSpace(selectedInstrument)
                                   && InstrumentFilters.Contains(selectedInstrument)
            ? selectedInstrument
            : "全部乐器";
        RefreshLibraryView();
    }

    private void SaveSelectedPreference()
    {
        if (SelectedMusicItem == null)
        {
            return;
        }

        SavePreference(SelectedMusicItem);
        _stateStore.Save();
    }

    private void SaveAllPreferences()
    {
        foreach (var item in MusicItems)
        {
            SavePreference(item);
        }

        _stateStore.Save();
    }

    private void SavePreference(PerformanceScore score)
    {
        _stateStore.State.Items[score.RelativePath] = new MusicItemPreference
        {
            OutputProfileName = score.OutputProfileName,
            Transpose = score.Transpose,
            DisabledTrackIndexes = score.Tracks.Where(x => !x.IsEnabled).Select(x => x.Index).ToList(),
            IsFavorite = score.IsFavorite,
            PlayCount = score.PlayCount,
            LastPlayedAt = score.LastPlayedAt
        };
    }

    private void RecordTrackPlayed(PerformanceScore score)
    {
        score.PlayCount++;
        score.LastPlayedAt = DateTime.UtcNow;
        SavePreference(score);
        _stateStore.Save();
        if (SelectedSortOption.Mode is MusicSortMode.RecentlyPlayed or MusicSortMode.MostPlayed)
        {
            RefreshLibraryView();
        }
    }

    private void ApplyMusicSort()
    {
        if (MusicItemsView is ListCollectionView listCollectionView)
        {
            listCollectionView.CustomSort = new MusicScoreComparer(SelectedSortOption.Mode);
        }
        else
        {
            MusicItemsView.Refresh();
        }

        UpdateVisibleItemsFlag();
    }

    private void RefreshLibraryView()
    {
        MusicItemsView.Refresh();
        UpdateVisibleItemsFlag();
    }

    private void UpdateVisibleItemsFlag()
    {
        HasVisibleMusicItems = !MusicItemsView.IsEmpty;
    }

    private void UpdateFavoriteCount()
    {
        FavoriteCount = MusicItems.Count(x => x.IsFavorite);
    }

    internal static int ResolvePlaybackStartIndex(
        IReadOnlyList<PerformanceScore> queue,
        PerformanceScore? selected)
    {
        if (queue.Count == 0)
        {
            return -1;
        }

        if (selected != null)
        {
            for (var i = 0; i < queue.Count; i++)
            {
                if (ReferenceEquals(queue[i], selected))
                {
                    return i;
                }
            }
        }

        return 0;
    }

    internal static int CompareScores(PerformanceScore? left, PerformanceScore? right, MusicSortMode mode)
    {
        if (ReferenceEquals(left, right))
        {
            return 0;
        }

        if (left == null)
        {
            return -1;
        }

        if (right == null)
        {
            return 1;
        }

        int result = mode switch
        {
            MusicSortMode.FavoriteFirst => right.IsFavorite.CompareTo(left.IsFavorite),
            MusicSortMode.RecentlyPlayed => CompareLastPlayedDescending(left, right),
            MusicSortMode.MostPlayed => ComparePlayCountDescending(left, right),
            _ => 0
        };

        if (result != 0)
        {
            return result;
        }

        if (mode is MusicSortMode.RecentlyPlayed or MusicSortMode.MostPlayed)
        {
            result = right.IsFavorite.CompareTo(left.IsFavorite);
            if (result != 0)
            {
                return result;
            }
        }

        return StringComparer.OrdinalIgnoreCase.Compare(left.RelativePath, right.RelativePath);
    }

    private static int CompareLastPlayedDescending(PerformanceScore left, PerformanceScore right)
    {
        var leftTicks = left.LastPlayedAt?.Ticks ?? 0L;
        var rightTicks = right.LastPlayedAt?.Ticks ?? 0L;
        return rightTicks.CompareTo(leftTicks);
    }

    private static int ComparePlayCountDescending(PerformanceScore left, PerformanceScore right)
    {
        var countCompare = right.PlayCount.CompareTo(left.PlayCount);
        return countCompare != 0 ? countCompare : CompareLastPlayedDescending(left, right);
    }

    private void AddMusicFolderToHistory(string folder)
    {
        var existingItem = MusicFolderHistory.FirstOrDefault(x =>
            string.Equals(x.FullPath, folder, StringComparison.OrdinalIgnoreCase));
        if (existingItem != null)
        {
            if (MusicFolderHistory.IndexOf(existingItem) == 0)
            {
                return;
            }

            MusicFolderHistory.Remove(existingItem);
        }

        MusicFolderHistory.Insert(0, new MusicFolderHistoryItem(folder));
        SaveMusicFolderHistory();
    }

    private void SaveMusicFolderHistory()
    {
        _stateStore.State.MusicFolderHistory = [.. MusicFolderHistory.Select(x => x.FullPath)];
        _stateStore.Save();
    }

    private void RestorePlaybackState()
    {
        if (SelectedMusicItem == null)
        {
            CurrentMusicItem = null;
            CurrentPositionMilliseconds = 0;
            TotalDurationMilliseconds = 1;
            CurrentTimeText = "00:00";
            TotalTimeText = "00:00";
            CurrentTrackName = "未播放";
            return;
        }

        var position = GetSavedPlaybackPosition(SelectedMusicItem);
        UpdateStoppedPlaybackDisplay(SelectedMusicItem, position);
        if (!string.Equals(
                _stateStore.State.CurrentTrackFullPath,
                SelectedMusicItem.FullPath,
                StringComparison.OrdinalIgnoreCase))
        {
            SavePlaybackState(SelectedMusicItem, TimeSpan.Zero, true);
        }
    }

    private TimeSpan GetSavedPlaybackPosition(PerformanceScore score)
    {
        if (!string.Equals(
                _stateStore.State.CurrentTrackFullPath,
                score.FullPath,
                StringComparison.OrdinalIgnoreCase))
        {
            return TimeSpan.Zero;
        }

        var milliseconds = _stateStore.State.CurrentPositionMilliseconds;
        if (double.IsNaN(milliseconds) || double.IsInfinity(milliseconds) || milliseconds <= 0)
        {
            return TimeSpan.Zero;
        }

        return TimeSpan.FromMilliseconds(Math.Min(milliseconds, score.Duration.TotalMilliseconds));
    }

    private void UpdateStoppedPlaybackDisplay(PerformanceScore score, TimeSpan position)
    {
        CurrentMusicItem = score;
        position = position > score.Duration ? score.Duration : position;
        CurrentPositionMilliseconds = position.TotalMilliseconds;
        TotalDurationMilliseconds = Math.Max(1, score.Duration.TotalMilliseconds);
        CurrentTimeText = FormatTime(position);
        TotalTimeText = FormatTime(score.Duration);
        CurrentTrackName = score.DisplayTitle;
    }

    private void SavePlaybackState(PerformanceScore score, TimeSpan position, bool force = false)
    {
        var pathChanged = !string.Equals(
            _lastSavedPlaybackPath,
            score.FullPath,
            StringComparison.OrdinalIgnoreCase);
        var playbackSecond = Math.Max(0, (long)position.TotalSeconds);

        _stateStore.State.CurrentTrackFullPath = score.FullPath;
        _stateStore.State.CurrentPositionMilliseconds = Math.Max(0, position.TotalMilliseconds);
        if (!force && !pathChanged && playbackSecond == _lastSavedPlaybackSecond)
        {
            return;
        }

        _lastSavedPlaybackPath = score.FullPath;
        _lastSavedPlaybackSecond = playbackSecond;
        _stateStore.Save();
    }

    private void OnMusicItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        HasMusicItems = MusicItems.Count > 0;
    }

    private void OnLibraryFilesChanged(object? sender, EventArgs e)
    {
        _ = Application.Current.Dispatcher.InvokeAsync(RefreshLibraryAsync).Task.Unwrap();
    }

    private void OnScoreParseFailed(object? sender, MusicScoreParseFailedEventArgs e)
    {
        _ = Application.Current.Dispatcher.BeginInvoke(() =>
        {
            _snackbarService.Show(
                "曲谱解析失败",
                $"已跳过 {Path.GetFileName(e.FilePath)}：{e.ErrorMessage}",
                ControlAppearance.Caution,
                null,
                TimeSpan.FromSeconds(5));
        });
    }

    private void OnPlaybackSnapshotChanged(object? sender, PlaybackSnapshot snapshot)
    {
        var playbackQueue = _activePlaybackQueue;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!_isSeeking)
            {
                CurrentPositionMilliseconds = snapshot.Position.TotalMilliseconds;
                CurrentTimeText = FormatTime(snapshot.Position);
            }

            TotalDurationMilliseconds = Math.Max(1, snapshot.Duration.TotalMilliseconds);
            TotalTimeText = FormatTime(snapshot.Duration);
            CurrentTrackName = string.IsNullOrWhiteSpace(snapshot.TrackName) ? "未播放" : snapshot.TrackName;
            IsPlaying = snapshot.State == MusicPlaybackState.Playing;
            IsPaused = snapshot.State == MusicPlaybackState.Paused;

            if (snapshot.State == MusicPlaybackState.Stopped)
            {
                _lastRecordedSessionTask = null;
                _lastRecordedQueueIndex = -1;
            }

            if (snapshot.QueueIndex >= 0
                && snapshot.QueueIndex < playbackQueue.Count)
            {
                var currentItem = playbackQueue[snapshot.QueueIndex];
                CurrentMusicItem = currentItem;
                if (!ReferenceEquals(SelectedMusicItem, currentItem))
                {
                    SelectedMusicItem = currentItem;
                }

                if (snapshot.State == MusicPlaybackState.Playing
                    && (!ReferenceEquals(_lastRecordedSessionTask, _sessionTask)
                        || _lastRecordedQueueIndex != snapshot.QueueIndex))
                {
                    _lastRecordedSessionTask = _sessionTask;
                    _lastRecordedQueueIndex = snapshot.QueueIndex;
                    RecordTrackPlayed(currentItem);
                }

                if (snapshot.State is MusicPlaybackState.Playing or MusicPlaybackState.Paused)
                {
                    SavePlaybackState(
                        currentItem,
                        snapshot.Position,
                        snapshot.State == MusicPlaybackState.Paused);
                }
            }
        });
    }

    private MusicInputMode GetInputMode()
    {
        return UseBackgroundInput
            ? MusicInputMode.BackgroundPostMessage
            : MusicInputMode.ForegroundSendInput;
    }

    private static string GetPlaybackModeText(MusicPlaybackMode mode)
    {
        return mode switch
        {
            MusicPlaybackMode.SingleLoop => "单曲循环",
            MusicPlaybackMode.Shuffle => "随机播放",
            _ => "顺序播放"
        };
    }

    private static string FormatTime(TimeSpan time)
    {
        return time.TotalHours >= 1
            ? time.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
            : time.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
    }

    private static string GetFolderDisplayName(string folder)
    {
        var trimmedPath = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var folderName = Path.GetFileName(trimmedPath);
        return string.IsNullOrWhiteSpace(folderName) ? folder : folderName;
    }
}

public sealed record MusicSortOption(MusicSortMode Mode, string Key, string DisplayName);

internal sealed class MusicScoreComparer(MusicSortMode mode) : System.Collections.IComparer
{
    public int Compare(object? x, object? y)
    {
        return MusicPageViewModel.CompareScores(x as PerformanceScore, y as PerformanceScore, mode);
    }
}

public sealed class MusicFolderHistoryItem(string fullPath)
{
    public string FullPath { get; } = fullPath;

    public string DisplayName
    {
        get
        {
            var trimmedPath = FullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var folderName = Path.GetFileName(trimmedPath);
            return string.IsNullOrWhiteSpace(folderName) ? FullPath : folderName;
        }
    }
}
