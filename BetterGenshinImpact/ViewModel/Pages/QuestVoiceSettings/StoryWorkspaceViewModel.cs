using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.QuestVoice;
using BetterGenshinImpact.GameTask.QuestVoice.Domain;
using BetterGenshinImpact.GameTask.QuestVoice.Features.PreSynthesis;
using BetterGenshinImpact.GameTask.QuestVoice.Genshin;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

/// <summary>
/// “剧情”页与卡片共用的当前剧情状态：选择剧情、浏览原文、预合成和缓存管理。
/// 选定的剧情同时用于实时配音：识别到的对白按剧情原文朗读，并优先播放已预合成的语音。
/// 本文件负责剧情加载与预合成；剧情列表见 .Catalog.cs，原文阅读流见 .Transcript.cs。
/// </summary>
public partial class StoryWorkspaceViewModel : ObservableObject
{
    /// <summary>Yatta 请求共用的 HTTP 客户端。</summary>
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    /// <summary>全局配置：剧情选择、配音语言和旅行者。</summary>
    private readonly QuestVoiceConfig _config;
    /// <summary>预合成服务，与实时配音共享语音后端互斥。</summary>
    private readonly QuestVoicePreSynthesisService _preSynthesis;
    /// <summary>剧情数据加载器，带本地缓存。</summary>
    private readonly QuestDataLoader _loader;
    /// <summary>Yatta 剧情数据源。</summary>
    private readonly YattaQuestDataSource _source = new();
    /// <summary>剧情目录缓存文件。</summary>
    private readonly string _catalogPath;
    /// <summary>角色目录编辑器，接收当前剧情的角色姓名。</summary>
    private readonly QuestVoiceCatalogViewModel _roles;
    /// <summary>当前剧情加载的取消源，新选择取消旧请求。</summary>
    private CancellationTokenSource? _selectionCancellation;
    /// <summary>预合成批次的取消源。</summary>
    private CancellationTokenSource? _batchCancellation;
    /// <summary>剧情目录是否已加载。</summary>
    private bool _catalogLoaded;
    /// <summary>只播放缓存 WAV 的界面预览播放器，不影响实时配音的播放。</summary>
    private readonly MediaPlayer _cachedPreview = new();

    /// <summary>全局配置，页面直接绑定配音语言。</summary>
    public QuestVoiceConfig Config => _config;
    /// <summary>全部章节目录。</summary>
    public ObservableCollection<YattaChapter> Chapters { get; } = [];
    /// <summary>当前剧情的双语对白，列表容器负责虚拟化。</summary>
    public ObservableCollection<DialogueRow> Lines { get; private set; } = [];

    /// <summary>当前聚焦的台词。</summary>
    [ObservableProperty] private DialogueRow? _selectedLine;
    /// <summary>剧情目录加载失败的说明；为空表示正常。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCatalogError))]
    private string _catalogError = "";
    /// <summary>当前剧情的统计摘要，例如“3 章 · 420 条对白”。</summary>
    [ObservableProperty] private string _selectionSummary = "";
    /// <summary>预合成进度文本。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreSynthesisActivity))]
    private string _preSynthesisStatus = "";
    /// <summary>已经完成的条数（包括复用缓存）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercent))]
    private int _completed;
    /// <summary>需要处理的总条数。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercent))]
    private int _total;
    /// <summary>复用已有语音的条数。</summary>
    [ObservableProperty] private int _cacheHits;
    /// <summary>生成失败的条数。</summary>
    [ObservableProperty] private int _failed;
    /// <summary>后台是否正在预合成。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    [NotifyPropertyChangedFor(nameof(CanGenerateSelectedStory))]
    [NotifyPropertyChangedFor(nameof(HasPreSynthesisActivity))]
    private bool _isGenerating;
    /// <summary>预合成是否已暂停（当前一句完成后暂停）。</summary>
    [ObservableProperty] private bool _isPaused;
    /// <summary>缓存目录的占用统计。</summary>
    [ObservableProperty] private string _cacheSummary = "";

    /// <summary>预合成期间不允许切换剧情或修改影响原文的设置。</summary>
    public bool IsEditable => !IsGenerating;
    /// <summary>是否有剧情目录错误。</summary>
    public bool HasCatalogError => !string.IsNullOrEmpty(CatalogError);
    /// <summary>运行中或有结果时显示进度区域。</summary>
    public bool HasPreSynthesisActivity => IsGenerating || !string.IsNullOrEmpty(PreSynthesisStatus);
    /// <summary>进度百分比，避免除以零。</summary>
    public double ProgressPercent => Total == 0 ? 0 : Math.Clamp(100d * Completed / Total, 0, 100);
    /// <summary>缓存目录，只包含本功能生成的 WAV。</summary>
    public string CacheDirectory => _preSynthesis.CacheDirectory;

    /// <summary>复用 BetterGI 的服务和配置，不新增独立账号或设置。</summary>
    public StoryWorkspaceViewModel(QuestVoiceSessionFactory factory, QuestVoiceConfig config, QuestVoiceService live,
        QuestVoiceCatalogViewModel roles)
    {
        _config = config;
        _roles = roles;
        _preSynthesis = new(factory, config, live);
        _catalogPath = Path.Combine(factory.ProgramDirectory, "User", "QuestVoice", "cache", "catalog-chs.json");
        _loader = new QuestDataLoader(_source, Http, new QuestJSONStore(Path.Combine(factory.ProgramDirectory, "User", "QuestVoice"), "cache/quests"));
        config.PropertyChanged += (_, args) =>
        {
            // 语言或旅行者变化会改变原文渲染；预合成期间保持本批次不变。
            if (args.PropertyName is nameof(QuestVoiceConfig.SpeechLanguage) or
                nameof(QuestVoiceConfig.TravelerNickname) or nameof(QuestVoiceConfig.FemaleTraveler))
                if (!IsGenerating) RebuildLines();
        };
        RefreshCacheSummary();
    }

    /// <summary>首次打开设置窗口才加载剧情目录，并把当前剧情角色交给角色页；失败可在剧情页重试。</summary>
    public async Task EnsureLoadedAsync()
    {
        await _roles.EnsureLoadedAsync();
        if (!_catalogLoaded) await LoadCatalogAsync(false);
        _roles.SetCurrentStorySpeakers(Lines.Select(line => line.Speaker), _config.SpeechLanguage);
    }

    /// <summary>强制向 Yatta 请求最新剧情目录。</summary>
    [RelayCommand]
    private Task RefreshCatalogAsync() => LoadCatalogAsync(true);

    /// <summary>先用本地缓存，失败再联网；网络异常时保留已有目录。</summary>
    private async Task LoadCatalogAsync(bool forceRefresh)
    {
        CatalogError = "";
        try
        {
            byte[] bytes;
            bool cache = !forceRefresh && File.Exists(_catalogPath);
            if (cache)
            {
                try
                {
                    bytes = await File.ReadAllBytesAsync(_catalogPath);
                    _ = YattaQuestCatalogReader.Read(bytes);
                }
                catch (Exception) { cache = false; bytes = []; }
            }
            else bytes = [];

            if (!cache)
            {
                using var response = await Http.GetAsync(_source.GetCatalogUri("chs"));
                response.EnsureSuccessStatusCode();
                bytes = await response.Content.ReadAsByteArrayAsync();
                if (bytes.Length > 16 * 1024 * 1024) throw new InvalidDataException("剧情目录超过 16 MiB。");
                _ = YattaQuestCatalogReader.Read(bytes);
                Directory.CreateDirectory(Path.GetDirectoryName(_catalogPath)!);
                var temporary = _catalogPath + "." + Guid.NewGuid().ToString("N");
                try { await File.WriteAllBytesAsync(temporary, bytes); File.Move(temporary, _catalogPath, true); }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }

            var records = YattaQuestCatalogReader.Read(bytes);
            ReadVerifiedEmptyChapters(bytes);
            Chapters.Clear();
            foreach (var chapter in records.OrderBy(x => x.Title, StringComparer.CurrentCulture))
                Chapters.Add(chapter);
            _catalogLoaded = true;
            OnCatalogLoaded();
        }
        catch (Exception error)
        {
            CatalogError = error is HttpRequestException or TaskCanceledException
                ? "无法连接剧情数据源（Yatta），请检查网络或代理后重试。"
                : "剧情目录读取失败：" + error.Message;
        }
    }

    /// <summary>
    /// 加载所选系列的全部章节；新选择会取消旧请求，迟到的旧结果不会覆盖最新选择。
    /// </summary>
    private async Task LoadSelectionAsync(IReadOnlyList<YattaChapter> chapters, string selectionName)
    {
        _selectionCancellation?.Cancel();
        var cts = new CancellationTokenSource();
        _selectionCancellation = cts;
        // 先进入加载状态，再清空上一次的内容，避免网络请求时看起来像没响应。
        StoryLoadFailure = "";
        StoryLoadingText = $"正在加载“{selectionName}”…";
        IsStoryLoading = true;
        SelectionSummary = "";
        _loadedPairs.Clear();
        Lines = [];
        TranscriptRows = [];
        OnPropertyChanged(nameof(Lines));
        OnPropertyChanged(nameof(TranscriptRows));
        _roles.SetCurrentStorySpeakers([], _config.SpeechLanguage);
        var loaded = new List<DialogueLanguageMap>();
        try
        {
            for (var index = 0; index < chapters.Count; index++)
            {
                cts.Token.ThrowIfCancellationRequested();
                var chapter = chapters[index];
                StoryLoadingText = $"正在加载“{selectionName}” · 第 {index + 1}/{chapters.Count} 章";
                var pair = await QuestLanguagePairLoader.LoadAsync(_loader, chapter.Id, cancellationToken: cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(_selectionCancellation, cts)) return;
                loaded.Add(pair);
            }
            if (!ReferenceEquals(_selectionCancellation, cts)) return;
            // 只有空对白的章节不进入阅读列表、角色列表和预合成；原始缓存保留。
            var readable = loaded.Where(HasReadableChapter).ToArray();
            var newEmpty = false;
            foreach (var empty in loaded.Except(readable))
                newEmpty |= _verifiedEmptyChapters.Add(empty.Chs.ChapterId);
            if (newEmpty) SaveVerifiedEmptyChapters();
            _loadedPairs.AddRange(readable);
            if (readable.Length == 0)
            {
                StoryLoadFailure = "所选剧情没有可阅读的对白。";
                RefreshCatalogRows();
                return;
            }
            RebuildLines();
            RefreshCatalogRows();
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_selectionCancellation, cts))
                StoryLoadFailure = cts.IsCancellationRequested ? "加载已取消，可以重试。"
                    : "剧情数据源响应超时，请检查网络或代理后重试。";
        }
        catch (Exception error)
        {
            if (ReferenceEquals(_selectionCancellation, cts))
                StoryLoadFailure = error is HttpRequestException
                    ? "无法连接剧情数据源（Yatta），请检查网络或代理后重试。"
                    : "读取剧情失败：" + error.Message;
        }
        finally
        {
            if (ReferenceEquals(_selectionCancellation, cts))
            {
                // 不允许旧请求的 finally 覆盖新选择的加载状态。
                IsStoryLoading = false;
                NotifyStoryDisplayChanged();
                _selectionCancellation = null;
            }
            cts.Dispose();
        }
    }

    /// <summary>按旅行者昵称、性别和配音语言重新渲染原文，不修改来源数据。</summary>
    private void RebuildLines()
    {
        if (_loadedPairs.Count == 0 || IsGenerating) return;
        var selectedKey = SelectedLine?.Key;
        var context = TextContext();
        var updated = new List<DialogueRow>();
        foreach (var pair in _loadedPairs)
            foreach (var mapping in pair.Entries.Where(e => e.Chs is { Type: "SingleDialog" }))
            {
                var cn = mapping.Chs!;
                string Render(QuestNode? n) => n?.Texts.FirstOrDefault()?.Template.Render(context)?.Trim() ?? "";
                var chinese = Render(cn);
                var japanese = Render(mapping.Jp);
                if (!string.IsNullOrWhiteSpace(chinese) || !string.IsNullOrWhiteSpace(japanese))
                    updated.Add(new(mapping, cn.Role, chinese, japanese));
            }
        Lines = new ObservableCollection<DialogueRow>(updated);
        OnPropertyChanged(nameof(Lines));
        RebuildTranscript();
        SelectedLine = Lines.FirstOrDefault(x => x.Key == selectedKey);
        _roles.SetCurrentStorySpeakers(Lines.Select(line => line.Speaker), _config.SpeechLanguage);
        SelectionSummary = $"{_loadedPairs.Count} 章 · {Lines.Count} 条对白 · {Lines.Count(x => x.CanSynthesize)} 条可预合成";
        NotifyStoryDisplayChanged();
    }

    /// <summary>为当前剧情全部可配对的对白预先生成语音；已生成的直接复用。</summary>
    [RelayCommand(CanExecute = nameof(CanGenerateSelectedStory))]
    private async Task StartPreSynthesisAsync()
    {
        if (!CanGenerateSelectedStory) return;
        var entries = Lines.Where(x => x.CanSynthesize).ToArray();
        var requests = entries.Select(x => new QuestPreSynthesisLine(x.Key, x.Speaker,
            _config.SpeechLanguage == "jpn" ? x.Japanese : x.Chinese)).ToArray();
        _batchCancellation = new CancellationTokenSource();
        IsPaused = false;
        IsGenerating = true;
        Completed = CacheHits = Failed = 0; Total = requests.Length;
        PreSynthesisStatus = "正在准备…";
        var progress = new Progress<QuestPreSynthesisProgress>(update =>
        {
            var row = Lines.FirstOrDefault(x => x.Key == update.Key);
            if (row is not null) row.State = update.State;
            Completed = update.Completed; Total = update.Total;
            CacheHits = update.CacheHits; Failed = update.Failed;
            PreSynthesisStatus = $"{Completed}/{Total} · 复用 {CacheHits} · 失败 {Failed} · {update.State}";
        });
        try
        {
            var result = await _preSynthesis.GenerateAsync(requests, _config.SpeechLanguage,
                async token => { while (IsPaused) await Task.Delay(200, token); },
                progress, _batchCancellation.Token);
            PreSynthesisStatus = result.Failed == 0
                ? $"已完成 {result.Completed} 条（其中 {result.CacheHits} 条复用已有语音）。"
                : $"已完成 {result.Completed}/{result.Total} 条，{result.Failed} 条失败；可再次点击继续补齐。";
        }
        catch (OperationCanceledException) { PreSynthesisStatus = $"已停止，保留已生成的 {Completed} 条。"; }
        catch (Exception error) { PreSynthesisStatus = "预合成中断：" + error.Message; }
        finally
        {
            IsGenerating = false;
            IsPaused = false;
            RefreshCacheSummary();
            _batchCancellation.Dispose();
            _batchCancellation = null;
        }
    }

    /// <summary>暂停新的合成；当前已发出的请求继续完成。</summary>
    [RelayCommand]
    private void PausePreSynthesis() { if (IsGenerating) { IsPaused = true; PreSynthesisStatus = "已暂停（当前一句完成后停止发送）"; } }

    /// <summary>继续剩余的预合成。</summary>
    [RelayCommand]
    private void ResumePreSynthesis() { IsPaused = false; }

    /// <summary>取消后续请求；正在合成的一句完成后退出，不强制中断后端。</summary>
    [RelayCommand]
    private void StopPreSynthesis() { _batchCancellation?.Cancel(); IsPaused = false; PreSynthesisStatus = "正在停止…"; }

    /// <summary>播放所选台词已预合成的语音；未生成时提示，不发起在线合成。</summary>
    [RelayCommand]
    private void PlayCachedWav()
    {
        _cachedPreview.Close();
        if (SelectedLine is not { } selected) return;
        var path = _preSynthesis.FindCachedWAV(selected.Key, _config.SpeechLanguage);
        if (path is null)
        {
            selected.State = "尚未生成语音";
            return;
        }
        try
        {
            _cachedPreview.Open(new Uri(path));
            _cachedPreview.Play();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            selected.State = "播放失败：" + error.Message;
        }
    }

    /// <summary>停止播放预合成语音。</summary>
    [RelayCommand]
    private void StopCachedWav() => _cachedPreview.Close();

    /// <summary>在资源管理器中打开预合成缓存目录。</summary>
    [RelayCommand]
    private void OpenCacheDirectory()
    {
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", CacheDirectory) { UseShellExecute = true });
        }
        catch (Exception error) { CacheSummary = "打开缓存目录失败：" + error.Message; }
    }

    /// <summary>确认后只清理本功能生成的 WAV 和索引，角色、声线和剧情数据保留。</summary>
    [RelayCommand]
    private async Task ClearCacheAsync()
    {
        if (IsGenerating) { CacheSummary = "请先停止预合成，再清理缓存。"; return; }
        if (!Directory.Exists(CacheDirectory)) { RefreshCacheSummary(); return; }
        if ((new DirectoryInfo(CacheDirectory).Attributes & FileAttributes.ReparsePoint) != 0)
        {
            CacheSummary = "缓存目录是链接路径，已拒绝自动清理。";
            return;
        }
        if (await ThemedMessageBox.QuestionAsync(
                "确定清理预合成的语音缓存吗？这些语音可以重新生成，角色、声线和剧情数据不受影响。",
                "清理预合成缓存") != MessageBoxResult.Yes) return;

        try
        {
            _cachedPreview.Close();
            foreach (var file in Directory.EnumerateFiles(CacheDirectory, "*.wav")) File.Delete(file);
            var index = Path.Combine(CacheDirectory, "line-index.json");
            if (File.Exists(index)) File.Delete(index);
            RefreshCacheSummary();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            RefreshCacheSummary();
            CacheSummary += "；部分文件清理失败：" + error.Message;
        }
    }

    /// <summary>统计本功能生成的 WAV 数量和大小。</summary>
    private void RefreshCacheSummary()
    {
        try
        {
            if (!Directory.Exists(CacheDirectory)) { CacheSummary = "暂无预合成语音"; return; }
            var files = Directory.EnumerateFiles(CacheDirectory, "*.wav").Select(path => new FileInfo(path)).ToArray();
            CacheSummary = files.Length == 0 ? "暂无预合成语音"
                : $"{files.Length} 条语音 · {files.Sum(file => file.Length) / 1048576d:F1} MB";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { CacheSummary = "缓存统计失败：" + error.Message; }
    }

    /// <summary>当前旅行者设置对应的原文模板上下文。</summary>
    private QuestTextContext TextContext() => new(_config.TravelerNickname,
        _config.FemaleTraveler ? TravelerGender.Female : TravelerGender.Male);
}
