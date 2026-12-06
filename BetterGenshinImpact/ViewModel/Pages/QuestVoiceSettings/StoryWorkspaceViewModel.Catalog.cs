using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using BetterGenshinImpact.GameTask.QuestVoice.Domain;
using BetterGenshinImpact.GameTask.QuestVoice.Genshin;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

/// <summary>剧情列表：按系列归并章节、搜索、选择与清除选择，以及加载状态。</summary>
public partial class StoryWorkspaceViewModel
{
    /// <summary>章节编号后缀（序章、第一章……），去掉后得到系列名称。</summary>
    private static readonly Regex ChapterSuffix = new(
        @"[\s·・:：-]*(序章|终章|終章|最终章|最終章|第[一二三四五六七八九十百零〇0-9]+章)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>当前剧情已加载的双语章节。</summary>
    private readonly List<DialogueLanguageMap> _loadedPairs = [];
    /// <summary>实际读取后确认没有对白的章节；不根据未读取的章节推断。</summary>
    private readonly HashSet<string> _verifiedEmptyChapters = new(StringComparer.Ordinal);
    /// <summary>空章节索引：只记录实际检查过的章节，与目录版本绑定，7 天后过期。</summary>
    private sealed record EmptyChapterIndex(string CatalogHash, DateTime CheckedUtc, string[] Ids);
    /// <summary>当前目录内容的哈希。</summary>
    private string _catalogHash = "";
    /// <summary>重建列表期间忽略选择变化，避免重复加载。</summary>
    private bool _rebuildingCatalog;
    /// <summary>空章节索引文件。</summary>
    private string EmptyChapterIndexPath => Path.Combine(Path.GetDirectoryName(_catalogPath)!, "verified-empty-chapters.json");

    /// <summary>剧情列表：系列与单独章节同列，点击即选中。</summary>
    public ObservableCollection<StoryCatalogRow> CatalogRows { get; } = [];
    /// <summary>剧情搜索文本，只筛选列表，不改变当前剧情。</summary>
    [ObservableProperty] private string _chapterSearch = "";
    /// <summary>当前剧情对应的列表行。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(SelectionLabel))]
    [NotifyPropertyChangedFor(nameof(ListSelection))]
    private StoryCatalogRow? _selectedCatalogRow;
    /// <summary>剧情列表的选中项；搜索结果不含当前剧情时列表推回的空值被忽略，不清除当前剧情。</summary>
    public StoryCatalogRow? ListSelection
    {
        get => SelectedCatalogRow;
        set { if (value is not null) SelectedCatalogRow = value; }
    }
    /// <summary>正在加载所选剧情。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoadedStory))]
    [NotifyPropertyChangedFor(nameof(HasStoryLoadError))]
    [NotifyPropertyChangedFor(nameof(CanGenerateSelectedStory))]
    private bool _isStoryLoading;
    /// <summary>所选剧情加载失败的说明；为空表示正常。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoadedStory))]
    [NotifyPropertyChangedFor(nameof(HasStoryLoadError))]
    [NotifyPropertyChangedFor(nameof(CanGenerateSelectedStory))]
    private string _storyLoadFailure = "";
    /// <summary>加载进度文本。</summary>
    [ObservableProperty] private string _storyLoadingText = "";

    /// <summary>是否选定了剧情。</summary>
    public bool HasSelection => SelectedCatalogRow is not null;
    /// <summary>卡片和剧情页标题显示的剧情名称。</summary>
    public string SelectionLabel => SelectedCatalogRow?.Title ?? "未选择剧情";
    /// <summary>所选剧情已成功加载，可阅读和预合成。</summary>
    public bool HasLoadedStory => !IsStoryLoading && string.IsNullOrEmpty(StoryLoadFailure) && _loadedPairs.Count > 0;
    /// <summary>所选剧情加载失败。</summary>
    public bool HasStoryLoadError => !IsStoryLoading && !string.IsNullOrEmpty(StoryLoadFailure);
    /// <summary>已加载完整剧情且有可配对的对白时才能预合成。</summary>
    public bool CanGenerateSelectedStory => IsEditable && HasLoadedStory && Lines.Any(line => line.CanSynthesize);

    /// <summary>集合内容就位后，通知由集合计算的面板状态。</summary>
    private void NotifyStoryDisplayChanged()
    {
        OnPropertyChanged(nameof(HasLoadedStory));
        OnPropertyChanged(nameof(HasStoryLoadError));
        OnPropertyChanged(nameof(CanGenerateSelectedStory));
        StartPreSynthesisCommand.NotifyCanExecuteChanged();
    }

    /// <summary>预合成开始或结束时刷新开始按钮。</summary>
    partial void OnIsGeneratingChanged(bool value) => StartPreSynthesisCommand.NotifyCanExecuteChanged();

    /// <summary>搜索时只重建列表，不发网络请求。</summary>
    partial void OnChapterSearchChanged(string value) => RefreshCatalogRows();

    /// <summary>选择一行即加载整个系列（或单章）并设为当前剧情。</summary>
    partial void OnSelectedCatalogRowChanged(StoryCatalogRow? row)
    {
        if (_rebuildingCatalog || row is null || IsGenerating) return;
        if (row.ChapterIds.Count == 0 || row.ChapterIds.Count > 100)
        {
            StoryLoadFailure = "该系列章节数无效（一次最多加载 100 章）。";
            return;
        }
        var chapters = row.ChapterIds.Select(id => Chapters.FirstOrDefault(c => c.Id == id)).ToArray();
        if (chapters.Any(c => c is null))
        {
            StoryLoadFailure = "剧情目录已更新，请点击刷新后重试。";
            return;
        }
        _config.SelectedChapterIds = row.ChapterIds.ToArray();
        _ = LoadSelectionAsync(chapters.Select(c => c!).ToArray(), row.Title);
    }

    /// <summary>网络故障后重试同一剧情；不接受只加载了一部分的系列。</summary>
    [RelayCommand]
    private async System.Threading.Tasks.Task ReloadSelectionAsync()
    {
        if (IsGenerating || SelectedCatalogRow is not { } row) return;
        var chapters = row.ChapterIds.Select(id => Chapters.FirstOrDefault(c => c.Id == id)).ToArray();
        if (chapters.Any(c => c is null))
        {
            StoryLoadFailure = "剧情目录已更新，请点击刷新后重试。";
            return;
        }
        await LoadSelectionAsync(chapters.Select(c => c!).ToArray(), row.Title);
    }

    /// <summary>不再使用剧情：实时配音直接朗读识别到的文字。</summary>
    [RelayCommand]
    private void ClearSelection()
    {
        if (IsGenerating) return;
        _selectionCancellation?.Cancel();
        _config.SelectedChapterIds = [];
        _rebuildingCatalog = true;
        try { SelectedCatalogRow = null; }
        finally { _rebuildingCatalog = false; }
        _loadedPairs.Clear();
        Lines = [];
        TranscriptRows = [];
        OnPropertyChanged(nameof(Lines));
        OnPropertyChanged(nameof(TranscriptRows));
        SelectionSummary = "";
        StoryLoadFailure = "";
        IsStoryLoading = false;
        PreSynthesisStatus = "";
        _roles.SetCurrentStorySpeakers([], _config.SpeechLanguage);
        NotifyStoryDisplayChanged();
    }

    /// <summary>目录加载后恢复上次选定的剧情。</summary>
    private void OnCatalogLoaded()
    {
        RefreshCatalogRows();
        var saved = _config.SelectedChapterIds ?? [];
        if (saved.Length == 0) return;
        var row = CatalogRows.FirstOrDefault(r => r.ChapterIds.SequenceEqual(saved, StringComparer.Ordinal))
            ?? CatalogRows.FirstOrDefault(r => r.Kind == "series" && r.ChapterIds.Contains(saved[0]))
            ?? CatalogRows.FirstOrDefault(r => r.ChapterIds.Count == 1 && r.ChapterIds[0] == saved[0]);
        if (row is not null) SelectedCatalogRow = row;
    }

    /// <summary>系列与单独章节同列，不需要逐级展开；搜索章节时可单独选中其中一章。</summary>
    private void RefreshCatalogRows()
    {
        if (_rebuildingCatalog) return;
        _rebuildingCatalog = true;
        try
        {
            var term = ChapterSearch.Trim();
            var all = Chapters.Where(IsVisibleChapter).ToArray();
            var next = new List<StoryCatalogRow>();
            foreach (var group in all.Where(c => SeriesName(c).Length > 0)
                         .GroupBy(SeriesName, StringComparer.Ordinal)
                         .OrderBy(g => g.Key, StringComparer.CurrentCulture))
            {
                var chapters = group.OrderBy(ChapterOrder).ThenBy(c => c.Id, StringComparer.Ordinal).ToArray();
                var matchesSeries = term.Length == 0 || group.Key.Contains(term, StringComparison.OrdinalIgnoreCase);
                if (matchesSeries || chapters.Any(c => Matches(c, term)))
                    next.Add(new("series/" + group.Key, "series", group.Key, chapters.Length + " 章",
                        chapters.Select(c => c.Id).ToArray()));
                if (term.Length > 0 && !matchesSeries)
                    foreach (var c in chapters.Where(c => Matches(c, term)))
                        next.Add(new("chapter/" + c.Id, "chapter", c.Title, ChapterNum(c), [c.Id], c));
            }
            foreach (var c in all.Where(c => SeriesName(c).Length == 0).OrderBy(c => c.Title, StringComparer.CurrentCulture))
            {
                if (term.Length > 0 && !Matches(c, term)) continue;
                next.Add(new("chapter/" + c.Id, "chapter", c.Title, "", [c.Id], c));
            }

            // 搜索结果不含当前剧情时仍保留选择，只是列表中不显示。
            var current = SelectedCatalogRow;
            CatalogRows.Clear();
            foreach (var row in next) CatalogRows.Add(row);
            var restored = next.FirstOrDefault(r => r.Key == current?.Key) ?? current;
            if (!ReferenceEquals(SelectedCatalogRow, restored)) SelectedCatalogRow = restored;
        }
        finally { _rebuildingCatalog = false; }
    }

    /// <summary>读取空章节索引；索引只是派生缓存，失败不影响浏览。</summary>
    private void ReadVerifiedEmptyChapters(byte[] catalogBytes)
    {
        _catalogHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(catalogBytes));
        _verifiedEmptyChapters.Clear();
        try
        {
            if (!File.Exists(EmptyChapterIndexPath)) return;
            var index = JsonSerializer.Deserialize<EmptyChapterIndex>(File.ReadAllText(EmptyChapterIndexPath));
            if (index is null || index.CatalogHash != _catalogHash ||
                DateTime.UtcNow - index.CheckedUtc > TimeSpan.FromDays(7)) return;
            foreach (var id in index.Ids) _verifiedEmptyChapters.Add(id);
        }
        catch (Exception) { /* 派生缓存可选，不阻止浏览剧情。 */ }
    }

    /// <summary>保存空章节索引；文件被占用时忽略。</summary>
    private void SaveVerifiedEmptyChapters()
    {
        if (_catalogHash.Length == 0) return;
        var temp = EmptyChapterIndexPath + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(EmptyChapterIndexPath)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(new EmptyChapterIndex(
                _catalogHash, DateTime.UtcNow, _verifiedEmptyChapters.OrderBy(id => id).ToArray())));
            File.Move(temp, EmptyChapterIndexPath, true);
        }
        catch (Exception) { /* 筛选不能因派生缓存被占用而失败。 */ }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
    }

    /// <summary>过滤测试、隐藏和未发布的章节。</summary>
    private static bool IsPublicChapter(YattaChapter chapter)
    {
        var name = chapter.Title.Trim();
        if (name.Length == 0 || name is "(暂无标题)" or "（暂无标题）") return false;
        if (name.Contains("(test)", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("（test）", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("$HIDDEN", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("$UNRELEASED", StringComparison.OrdinalIgnoreCase)) return false;
        if (chapter.Raw.ValueKind == JsonValueKind.Object &&
            chapter.Raw.TryGetProperty("chapterCount", out var count) &&
            count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var n) && n <= 0)
            return false;
        return true;
    }

    /// <summary>公开且未被确认为空的章节才显示。</summary>
    private bool IsVisibleChapter(YattaChapter chapter) =>
        IsPublicChapter(chapter) && !_verifiedEmptyChapters.Contains(chapter.Id);

    /// <summary>章节中是否有实际可读的对白，而不只是元数据或空占位。</summary>
    private bool HasReadableChapter(DialogueLanguageMap pair)
    {
        var context = TextContext();
        static bool Readable(QuestDocument doc, QuestTextContext ctx) =>
            doc.Nodes.Any(node => node.Texts.Any(text => !string.IsNullOrWhiteSpace(text.Template.Render(ctx))));
        return Readable(pair.Chs, context) || Readable(pair.Jp, context);
    }

    /// <summary>读取章节编号，例如“须弥 · 第一章”。</summary>
    private static string ChapterNum(YattaChapter chapter) =>
        chapter.Raw.ValueKind == JsonValueKind.Object &&
        chapter.Raw.TryGetProperty("chapterNum", out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? "" : "";

    /// <summary>去掉章节编号后缀得到系列名称；没有系列时为空。</summary>
    private static string SeriesName(YattaChapter chapter)
    {
        var chapterNum = ChapterNum(chapter);
        var name = ChapterSuffix.Replace(chapterNum, "").Trim(' ', '·', '・');
        return name.Length > 0 && name != chapterNum ? name : "";
    }

    /// <summary>按序章、第一章、第二章……终章排序，而不是按汉字字典序。</summary>
    private static int ChapterOrder(YattaChapter chapter)
    {
        var label = ChapterNum(chapter);
        if (label.EndsWith("序章", StringComparison.Ordinal)) return 0;
        if (label.EndsWith("终章", StringComparison.Ordinal) || label.EndsWith("終章", StringComparison.Ordinal)) return 1000;
        var match = Regex.Match(label, @"第([一二三四五六七八九十百零〇0-9]+)章$");
        if (!match.Success) return 500;
        var value = match.Groups[1].Value;
        if (int.TryParse(value, out var number)) return number;
        static int Digit(char c) => c switch
        {
            '一' => 1, '二' => 2, '三' => 3, '四' => 4, '五' => 5,
            '六' => 6, '七' => 7, '八' => 8, '九' => 9, _ => 0
        };
        if (value.Length == 1) return value == "十" ? 10 : Digit(value[0]);
        var tens = value.IndexOf('十');
        if (tens >= 0)
        {
            var prefix = tens == 0 ? 1 : Digit(value[0]);
            var ones = tens + 1 == value.Length ? 0 : Digit(value[tens + 1]);
            return prefix * 10 + ones;
        }
        return 500;
    }

    /// <summary>章节标题或编号是否包含搜索词。</summary>
    private static bool Matches(YattaChapter c, string term) =>
        c.Label.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        ChapterNum(c).Contains(term, StringComparison.OrdinalIgnoreCase);
}
