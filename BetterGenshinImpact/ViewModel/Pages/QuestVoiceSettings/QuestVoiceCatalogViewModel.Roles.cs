using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Data;
using System.Windows.Threading;
using BetterGenshinImpact.GameTask.QuestVoice.Core.Routing;
using BetterGenshinImpact.GameTask.QuestVoice.Features.Routing;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

/// <summary>
/// “角色”页：旅行者、旁白、其他角色三条固定规则，以及具体角色的声线分配。
/// 当前剧情只提供角色姓名来源；所有分配都写回同一份角色目录草稿。
/// </summary>
public partial class QuestVoiceCatalogViewModel
{
    /// <summary>角色筛选：全部。</summary>
    public const int RoleFilterAll = 0;
    /// <summary>角色筛选：当前剧情出场的角色。</summary>
    public const int RoleFilterCurrentStory = 1;
    /// <summary>角色筛选：尚未分配专属声线的角色。</summary>
    public const int RoleFilterUnassigned = 2;

    /// <summary>当前剧情的角色姓名，切换剧情不丢失既有角色档案。</summary>
    private readonly HashSet<string> _storyNames = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>当前剧情的配音语言，仅用于按语言后缀自动匹配声线名称。</summary>
    private string _storyLanguage = "jpn";

    /// <summary>筛选视图，刷新时保留选中项；首次访问时创建。</summary>
    private ICollectionView? _filteredSpeakers;
    /// <summary>是否已排队一次筛选刷新，合并同一轮的多次变化。</summary>
    private bool _filterRefreshQueued;
    /// <summary>角色搜索文本，同时匹配名称、别名和识别纠错。</summary>
    [ObservableProperty] private string _speakerSearch = "";
    /// <summary>角色列表筛选，取值见 RoleFilter* 常量。</summary>
    [ObservableProperty] private int _roleFilter;
    /// <summary>选中角色，右侧显示它的名称、别名和识别纠错。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSpeakerVoiceId))]
    [NotifyPropertyChangedFor(nameof(HasSelectedSpeaker))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSpeakerCommand))]
    private SpeakerItem? _selectedSpeaker;

    /// <summary>是否选中了角色。</summary>
    public bool HasSelectedSpeaker => SelectedSpeaker is not null;
    /// <summary>当前剧情的角色数，显示在筛选项旁。</summary>
    public int StoryRoleCount => _storyNames.Count;
    /// <summary>当前剧情中尚未分配专属声线的角色数。</summary>
    public int StoryUnassignedCount => CurrentStorySpeakers.Count(x => !x.HasVoice);
    /// <summary>剧情页显示的角色摘要。</summary>
    public string StoryRoleSummary => _storyNames.Count == 0 ? ""
        : StoryUnassignedCount == 0 ? $"本剧情 {_storyNames.Count} 个角色，均已分配声线"
        : $"本剧情 {_storyNames.Count} 个角色，{StoryUnassignedCount} 个使用默认声线";

    /// <summary>旅行者以外的角色，按筛选和搜索过滤；刷新时保留选中项。</summary>
    public ICollectionView FilteredSpeakers
    {
        get
        {
            if (_filteredSpeakers is not null) return _filteredSpeakers;
            _filteredSpeakers = new ListCollectionView(Speakers) { Filter = x => x is SpeakerItem item && MatchesFilter(item) };
            return _filteredSpeakers;
        }
    }

    /// <summary>角色是否显示在当前筛选和搜索结果中。</summary>
    private bool MatchesFilter(SpeakerItem x) =>
        !IsTravelerSpeakerRow(x) &&
        RoleFilter switch
        {
            RoleFilterCurrentStory => IsStorySpeaker(x),
            RoleFilterUnassigned => !x.HasVoice,
            _ => true
        } &&
        (string.IsNullOrWhiteSpace(SpeakerSearch) || string.Join("\n", x.Id, x.Names, x.Aliases, x.Corrections)
            .Contains(SpeakerSearch.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>延后到本轮输入处理之后刷新筛选，避免行内下拉提交时所在行被移除。</summary>
    private void RefreshSpeakerFilter()
    {
        if (_filteredSpeakers is null || _filterRefreshQueued) return;
        _filterRefreshQueued = true;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _filterRefreshQueued = false;
            _filteredSpeakers?.Refresh();
        }));
    }

    /// <summary>搜索文本变化后刷新列表。</summary>
    partial void OnSpeakerSearchChanged(string value) => RefreshSpeakerFilter();
    /// <summary>筛选变化后刷新列表。</summary>
    partial void OnRoleFilterChanged(int value) => RefreshSpeakerFilter();

    /// <summary>选中角色的声线；下拉的暂时空选择不覆盖已有分配。</summary>
    public string? SelectedSpeakerVoiceId
    {
        get => SelectedSpeaker?.VoiceId;
        set { if (CanEditDraft && SelectedSpeaker is not null && value is not null) { SelectedSpeaker.VoiceId = value; OnPropertyChanged(); } }
    }

    /// <summary>旅行者声线；首次分配时自动创建旅行者角色，内部保留已有主角身份。</summary>
    public string TravelerVoiceId
    {
        get => Speakers.FirstOrDefault(x => Same(x.OriginalId, TravelerId) || Same(x.Id, TravelerId))?.VoiceId ?? "";
        set
        {
            if (!CanEditDraft || value is null) return;
            var traveler = Speakers.FirstOrDefault(x => Same(x.OriginalId, TravelerId) || Same(x.Id, TravelerId));
            if (traveler is null)
            {
                var id = UniqueId("traveler", Speakers.Select(x => x.Id));
                traveler = new(new(id, ["旅行者"], Array.Empty<string>(), Array.Empty<string>(), null));
                AddSpeakerItem(traveler);
                TravelerId = id;
            }
            traveler.VoiceId = value;
            OnPropertyChanged();
        }
    }

    /// <summary>当前剧情出场且已建档的角色。</summary>
    private IEnumerable<SpeakerItem> CurrentStorySpeakers =>
        Speakers.Where(speaker => !IsTravelerSpeakerRow(speaker) && IsStorySpeaker(speaker));

    /// <summary>新增角色并选中，供手动补充剧情外的角色。</summary>
    [RelayCommand(CanExecute = nameof(CanEditDraft))]
    private void AddSpeaker() => Edit(() =>
    {
        // 未保存的旧身份仍供引用迁移使用，必须与当前身份一起预留。
        var id = UniqueId("speaker", Speakers.SelectMany(x => new[] { x.Id, x.OriginalId }));
        var item = new SpeakerItem(new(id, ["新角色"], Array.Empty<string>(), Array.Empty<string>(), null));
        AddSpeakerItem(item);
        SpeakerSearch = ""; RoleFilter = RoleFilterAll;
        SelectedSpeaker = item; MarkDraftChanged(); NotifyLists();
    });

    /// <summary>删除选中角色；当前旅行者不能删除。</summary>
    [RelayCommand(CanExecute = nameof(CanDeleteSpeaker))]
    private void DeleteSpeaker() => Edit(() =>
    {
        if (SelectedSpeaker is not { } item) return;
        if (Same(TravelerId, item.Id) || Same(TravelerId, item.OriginalId)) throw new InvalidOperationException("该角色是旅行者，不能删除。");
        if (!ConfirmChange("确定删除角色“" + item.DisplayName + "”吗？")) return;
        item.PropertyChanged -= OnSpeakerChanged; Speakers.Remove(item); SelectedSpeaker = null; MarkDraftChanged(); NotifyLists();
    });

    /// <summary>选中角色且可编辑时才能删除。</summary>
    private bool CanDeleteSpeaker() => CanEditDraft && SelectedSpeaker is not null;

    /// <summary>
    /// 为当前剧情中未分配的角色按名称自动分配：声线名称与角色名完全相同，或为“角色名_JP / 角色名 日语”等带本次语言后缀的形式。
    /// 有多个候选的角色保持不变，留给用户手动选择。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanEditDraft))]
    private void AutoBindStoryVoices() => Edit(() =>
    {
        var changed = 0;
        var ambiguous = 0;
        foreach (var speaker in CurrentStorySpeakers.Where(item => !item.HasVoice).ToArray())
        {
            var names = NamesOf(speaker).Where(name => name != speaker.Id).ToArray();
            var candidates = Profiles.Where(profile =>
                names.Any(name => IsExplicitVoiceMatch(profile.Name, name, _storyLanguage))).ToArray();
            if (candidates.Length > 1) { ambiguous++; continue; }
            if (candidates.Length != 1) continue;
            speaker.VoiceId = candidates[0].Id;
            changed++;
        }
        EditStatus = ambiguous == 0 ? $"已按名称分配 {changed} 个角色。"
            : $"已按名称分配 {changed} 个角色；{ambiguous} 个角色有多个同名声线，请手动选择。";
        _owner.CommandError = "";
    });

    /// <summary>语言后缀必须独立于角色名；不把角色名子串误判为完整声线。</summary>
    private static bool IsExplicitVoiceMatch(string voiceName, string role, string language)
    {
        var candidate = voiceName.Trim();
        if (string.Equals(candidate, role, StringComparison.OrdinalIgnoreCase)) return true;
        var suffixes = language == "jpn"
            ? new[] { "_JA", "_JP", "-JA", "-JP", " 日语", " 日本語" }
            : new[] { "_ZH", "_CHS", "-ZH", "-CHS", " 中文", " 汉语" };
        return suffixes.Any(suffix =>
            string.Equals(candidate, role + suffix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>由剧情页广播当前剧情的角色姓名；未建档的角色自动加入草稿（不猜测声线），以便直接分配。</summary>
    public void SetCurrentStorySpeakers(IEnumerable<string> names, string language)
    {
        _storyNames.Clear();
        foreach (var name in names.Where(name => !string.IsNullOrWhiteSpace(name)))
        {
            var speaker = name.Trim();
            if (!IsTravelerStoryName(speaker)) _storyNames.Add(speaker);
        }
        _storyLanguage = language is "jpn" or "chs" ? language : "jpn";
        if (IsLoaded && CanEditDraft)
        {
            var missing = _storyNames
                .Where(name => !Speakers.Any(item => NamesOf(item).Contains(name, StringComparer.OrdinalIgnoreCase)))
                .OrderBy(name => name, StringComparer.CurrentCulture).ToArray();
            foreach (var name in missing)
            {
                var id = UniqueId("story", Speakers.SelectMany(x => new[] { x.Id, x.OriginalId }));
                AddSpeakerItem(new SpeakerItem(new SpeakerDefinition(id, [name], Array.Empty<string>(), Array.Empty<string>(), null)));
            }
            if (missing.Length > 0) MarkDraftChanged();
        }
        NotifyStorySpeakersChanged();
    }

    /// <summary>角色或剧情变化时刷新筛选列表和剧情摘要。</summary>
    private void NotifyStorySpeakersChanged()
    {
        RefreshSpeakerFilter();
        OnPropertyChanged(nameof(StoryRoleCount));
        OnPropertyChanged(nameof(StoryUnassignedCount));
        OnPropertyChanged(nameof(StoryRoleSummary));
    }

    /// <summary>仅独立的旅行者称呼或已配置的昵称视为旅行者。</summary>
    private bool IsTravelerStoryName(string name) =>
        TravelerSpeakerNames.IsGeneric(name) ||
        Same(name, _owner.Config.TravelerNickname) && !string.IsNullOrWhiteSpace(_owner.Config.TravelerNickname) ||
        Lines(PlayerNames).Any(alias => Same(name, alias));

    /// <summary>旅行者行由上方固定规则管理，不出现在普通角色列表中。</summary>
    private bool IsTravelerSpeakerRow(SpeakerItem speaker) =>
        Same(speaker.Id, TravelerId) || Same(speaker.OriginalId, TravelerId) ||
        Lines(speaker.Names) is { Length: > 0 } names && names.All(TravelerSpeakerNames.IsGeneric);

    /// <summary>只删除旧版自动创建、未分配声线的旅行者行，不动手动命名或已编辑的角色。</summary>
    private static bool IsSafeObsoleteTravelerAutoRow(SpeakerDefinition speaker, string? protagonistId) =>
        !Same(speaker.Id, protagonistId) &&
        speaker.Id.StartsWith("story", StringComparison.OrdinalIgnoreCase) &&
        speaker.Id.Length > 5 && speaker.Id[5..].All(char.IsDigit) &&
        string.IsNullOrWhiteSpace(speaker.VoiceId) &&
        speaker.Names.Count == 1 && TravelerSpeakerNames.IsGeneric(speaker.Names[0]) &&
        speaker.Aliases.Count == 0 && speaker.Corrections.Count == 0;

    /// <summary>角色是否出现在当前剧情中。</summary>
    private bool IsStorySpeaker(SpeakerItem speaker) => NamesOf(speaker).Any(name => _storyNames.Contains(name));

    /// <summary>严格比较正式名、别名和 ID，避免“派蒙”误匹配到包含这个词的另一人。</summary>
    private static IEnumerable<string> NamesOf(SpeakerItem speaker) =>
        speaker.Names.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Concat(speaker.Aliases.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Append(speaker.Id.Trim());

    /// <summary>挂接角色行级草稿通知。</summary>
    private void AddSpeakerItem(SpeakerItem item) { item.PropertyChanged += OnSpeakerChanged; Speakers.Add(item); }

    /// <summary>角色改动进入草稿，并刷新筛选与旅行者显示。</summary>
    private void OnSpeakerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_loading) MarkDraftChanged();
        OnPropertyChanged(nameof(TravelerVoiceId));
        // 编辑名称时不重建列表，避免正在输入的行跳动；声线变化会影响“未分配”筛选和剧情摘要。
        if (e.PropertyName == nameof(SpeakerItem.VoiceId)) NotifyStorySpeakersChanged();
    }

    /// <summary>选择旅行者预设（aether/lumine）时自动补齐对应角色。</summary>
    partial void OnTravelerIdChanged(string value)
    {
        if (_loading || !CanEditDraft || string.IsNullOrWhiteSpace(value) || Speakers.Any(x => Same(x.Id, value))) return;
        if (value is not ("aether" or "lumine")) return;
        var name = value == "aether" ? "空" : "荧";
        AddSpeakerItem(new(new(value, [name], Array.Empty<string>(), Array.Empty<string>(), null)));
        MarkDraftChanged(); NotifyLists();
    }
}
