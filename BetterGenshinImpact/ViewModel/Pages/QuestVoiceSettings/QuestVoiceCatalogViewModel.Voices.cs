using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.QuestVoice.Core.Routing;
using BetterGenshinImpact.GameTask.QuestVoice.Core.TTS;
using BetterGenshinImpact.GameTask.QuestVoice.Features.Routing;
using BetterGenshinImpact.GameTask.QuestVoice.Features.TTS;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

/// <summary>“声线”页：新建、编辑、试听和删除可分配给角色的声音。</summary>
public partial class QuestVoiceCatalogViewModel
{
    /// <summary>正在编辑的声线。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedProfile))]
    [NotifyPropertyChangedFor(nameof(SelectedProfileEngine))]
    [NotifyPropertyChangedFor(nameof(CanBrowseSelectedProfileAssets))]
    [NotifyCanExecuteChangedFor(nameof(DeleteProfileCommand))]
    [NotifyCanExecuteChangedFor(nameof(PreviewProfileCommand))]
    private VoiceProfileItem? _selectedProfile;
    /// <summary>声线试听文本。</summary>
    [ObservableProperty] private string _previewText = "你好，旅行者。欢迎来到提瓦特。";
    /// <summary>正在试听声线，用于切换试听与停止按钮。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviewProfileCommand))]
    private bool _isPreviewing;
    /// <summary>声线试听结果。</summary>
    [ObservableProperty] private string _previewStatus = "";

    /// <summary>所有引擎，供声线选择所属引擎。</summary>
    public IReadOnlyList<TtsProviderInfo> Providers => TtsProviderRegistry.Providers;
    /// <summary>声线的服务实例选项；空表示跟随引擎设置。</summary>
    public IReadOnlyList<KeyValuePair<string, string>> InstanceChoices { get; } =
        [new("", "跟随引擎设置"), new("local", "本地服务"), new("remote", "远程服务")];
    /// <summary>是否选中了声线，未选中时显示空状态。</summary>
    public bool HasSelectedProfile => SelectedProfile is not null;
    /// <summary>选中声线所属引擎的设置，提供声音列表和刷新命令。</summary>
    public EngineSettingsViewModel? SelectedProfileEngine => _owner.EngineFor(SelectedProfile?.ProviderId);
    /// <summary>远程实例只接受服务器上的路径，浏览按钮仅对本机实例可用。</summary>
    public bool CanBrowseSelectedProfileAssets => SelectedProfile is { } item && !UsesServerPaths(item);

    /// <summary>当前的声线选项；内容不变时保持同一实例，避免下拉列表反复重建。</summary>
    private IReadOnlyList<VoiceChoice> _voiceChoices = [new("", "使用默认")];

    /// <summary>所有声线下拉共用的选项：第一项为“使用默认”，失效引用保留显示，不把空选择回写成第一项。</summary>
    public IReadOnlyList<VoiceChoice> VoiceChoices => _voiceChoices;

    /// <summary>根据草稿计算声线选项，附带引擎名称和本机文件诊断。</summary>
    private List<VoiceChoice> BuildVoiceChoices()
    {
        var choices = new List<VoiceChoice> { new("", "使用默认") };
        foreach (var item in Profiles)
        {
            var info = TtsProviderRegistry.Providers.FirstOrDefault(x => x.Id == item.ProviderId);
            var diagnostic = info is null ? " · 引擎不可用" : "";
            if (item.IsIncomplete) diagnostic = " · 未填写完整";
            else if (item.UsesGptAssets && !UsesServerPaths(item))
            {
                try
                {
                    if (RoutingVoiceAssets.HasMissingLocalFiles(BuildProfile(item))) diagnostic = " · 文件缺失";
                }
                catch { diagnostic = " · 路径无效"; }
            }
            choices.Add(new(item.OriginalId, $"{item.Name} · {info?.DisplayName ?? item.ProviderId}{diagnostic}"));
        }
        foreach (var id in Speakers.Select(x => x.VoiceId).Concat([FallbackVoiceId, NarratorVoiceId]).Where(x => !string.IsNullOrEmpty(x)).Distinct())
            if (!choices.Any(x => Same(x.Id, id))) choices.Add(new(id, $"已删除的声线：{id}"));
        return choices;
    }

    /// <summary>
    /// 声线列表或名称变化时统一通知所有下拉和特殊角色。
    /// 选项替换后重新推送各下拉的当前值：列表重建时推回的暂时空值已被忽略，界面需要恢复显示。
    /// </summary>
    private void NotifyVoiceChoices()
    {
        var next = BuildVoiceChoices();
        if (!next.SequenceEqual(_voiceChoices))
        {
            _voiceChoices = next;
            OnPropertyChanged(nameof(VoiceChoices));
            foreach (var speaker in Speakers) speaker.RefreshVoice();
        }
        OnPropertyChanged(nameof(TravelerVoiceId));
        OnPropertyChanged(nameof(SelectedFallbackVoiceId));
        OnPropertyChanged(nameof(SelectedNarratorVoiceId));
        OnPropertyChanged(nameof(SelectedSpeakerVoiceId));
        OnPropertyChanged(nameof(CanBrowseSelectedProfileAssets));
    }

    /// <summary>该声线是否使用服务器上的路径（远程实例，或跟随引擎且引擎当前为远程）。</summary>
    private bool UsesServerPaths(VoiceProfileItem item) =>
        item.InstanceId == "remote" || item.InstanceId == "" && _factory.RoutingServerSidePaths;

    /// <summary>新建声线：默认使用默认引擎，并带上该引擎的默认声音，选中后直接编辑。</summary>
    [RelayCommand(CanExecute = nameof(CanEditDraft))]
    private void AddProfile() => Edit(() =>
    {
        var providerId = _owner.Config.ProviderId;
        var id = UniqueId("voice", Profiles.SelectMany(x => new[] { x.Id, x.OriginalId }));
        var name = "新声线 " + (Profiles.Count + 1);
        var defaultVoice = TtsProviderRegistry.GetInfo(providerId).Capabilities.PresetVoices ? _factory.Engine(providerId).VoiceId : null;
        var item = new VoiceProfileItem(new(id, name, "", "", "", "", ProviderId: providerId, ProviderVoiceId: defaultVoice));
        AddProfileItem(item); SelectedProfile = item; MarkDraftChanged(); NotifyLists();
    });

    /// <summary>
    /// 删除声线：参数为右键菜单所在的声线，为空时删除当前选中的声线。
    /// 仍被角色、旁白或“其他角色”使用时，确认后这些位置改回“使用默认”。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDeleteProfile))]
    private void DeleteProfile(VoiceProfileItem? target) => Edit(() =>
    {
        if ((target ?? SelectedProfile) is not { } item) return;
        bool References(string? value) => Same(value, item.Id) || Same(value, item.OriginalId);
        var speakers = Speakers.Where(x => References(x.VoiceId)).ToList();
        var references = speakers.Select(x => Same(x.OriginalId, TravelerId) ? "旅行者" : x.DisplayName).ToList();
        if (References(FallbackVoiceId)) references.Add("其他角色");
        if (References(NarratorVoiceId)) references.Add("旁白");
        var message = references.Count == 0 ? "确定删除声线“" + item.Name + "”吗？"
            : "声线“" + item.Name + "”正分配给：" + string.Join("、", references.Take(8)) + (references.Count > 8 ? " 等" : "")
              + "。\n删除后这些位置改为使用默认声线。确定删除吗？";
        if (!ConfirmChange(message)) return;
        // 先解除引用再移除，保证目录中不留悬空引用。
        foreach (var speaker in speakers) speaker.VoiceId = "";
        if (References(FallbackVoiceId)) FallbackVoiceId = "";
        if (References(NarratorVoiceId)) NarratorVoiceId = "";
        var index = Profiles.IndexOf(item);
        item.PropertyChanged -= OnProfileChanged; Profiles.Remove(item);
        if (SelectedProfile is null || ReferenceEquals(SelectedProfile, item))
            SelectedProfile = Profiles.Count == 0 ? null : Profiles[Math.Clamp(index, 0, Profiles.Count - 1)];
        MarkDraftChanged(); NotifyLists();
    });

    /// <summary>有目标声线（右键所在项或当前选中项）且可编辑时才能删除。</summary>
    private bool CanDeleteProfile(VoiceProfileItem? target) => CanEditDraft && (target ?? SelectedProfile) is not null;

    /// <summary>试听选中声线（可以是未保存的草稿），与正式会话共用互斥、取消和排空。</summary>
    [RelayCommand(CanExecute = nameof(CanPreviewProfile))]
    private async Task PreviewProfileAsync(CancellationToken token)
    {
        IsPreviewing = true;
        PreviewStatus = "正在合成…";
        try
        {
            RequireEditable(); _owner.CommandError = "";
            if (SelectedProfile is null) throw new InvalidOperationException("请先选择声线。");
            await _service.TestVoiceAsync(PreviewText, BuildProfile(SelectedProfile), token);
            PreviewStatus = "试听完成。";
        }
        catch (OperationCanceledException) { PreviewStatus = "试听已停止。"; }
        catch (Exception exception) when (exception is VoiceException or InvalidOperationException)
        { PreviewStatus = "试听失败：" + exception.Message; }
        catch (Exception) { PreviewStatus = "试听失败，请检查引擎连接和声线设置。"; }
        finally { IsPreviewing = false; }
    }

    /// <summary>选中声线、可编辑且不在试听中时才能试听。</summary>
    private bool CanPreviewProfile() => CanEditDraft && SelectedProfile is not null && !IsPreviewing;

    /// <summary>停止试听，繁忙状态下仍可执行。</summary>
    [RelayCommand]
    private void CancelPreview() => _service.CancelTestSpeech();

    /// <summary>为本机 GPT-SoVITS 声线选择权重或参考音频文件；远程实例需填写服务器路径。</summary>
    [RelayCommand]
    private void BrowseProfileAsset(string kind) => Edit(() =>
    {
        if (SelectedProfile is not { } item) return;
        if (UsesServerPaths(item)) throw new InvalidOperationException("远程服务请直接填写服务器上的路径。");
        var (title, filter, current) = kind switch
        {
            "gpt" => ("选择 GPT 权重文件", "GPT 权重 (*.ckpt)|*.ckpt", item.GptWeightsPath),
            "sovits" => ("选择 SoVITS 权重文件", "SoVITS 权重 (*.pth)|*.pth", item.SovitsWeightsPath),
            _ => ("选择参考音频", "参考音频 (*.wav;*.mp3;*.flac;*.ogg)|*.wav;*.mp3;*.flac;*.ogg", item.ReferenceAudioPath)
        };
        if (QuestVoiceSettingsViewModel.PickFile(title, filter, current, useRelativeIfUnderStartup: false) is not { } selected) return;
        if (kind == "gpt") item.GptWeightsPath = selected;
        else if (kind == "sovits") item.SovitsWeightsPath = selected;
        else item.ReferenceAudioPath = selected;
    });

    /// <summary>本地草稿相对路径始终以已加载目录为基准，导出和试听不能随目标或工作目录漂移。</summary>
    private RoutingVoice BuildProfile(VoiceProfileItem item)
    {
        var voice = item.Build();
        var usesAssets = TtsProviderRegistry.GetInfo(voice.ProviderId).Capabilities.VoiceAssets;
        var remote = voice.InstanceId is null ? _factory.RoutingServerSidePaths : voice.InstanceId == "remote";
        if (!usesAssets || remote) return voice;
        var directory = Path.GetDirectoryName(Path.GetFullPath(_loadedPath ?? _factory.RoutingCatalogPath))!;
        string Asset(string path) => string.IsNullOrWhiteSpace(path) ? "" : Path.GetFullPath(path, directory);
        return voice with
        {
            GptWeightsPath = Asset(voice.GptWeightsPath), SovitsWeightsPath = Asset(voice.SovitsWeightsPath),
            ReferenceAudioPath = Asset(voice.ReferenceAudioPath)
        };
    }

    /// <summary>挂接声线行级草稿通知。</summary>
    private void AddProfileItem(VoiceProfileItem item) { item.PropertyChanged += OnProfileChanged; Profiles.Add(item); }

    /// <summary>声线任一字段改动都进入草稿；切换引擎时刷新声音列表来源。</summary>
    private void OnProfileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_loading) MarkDraftChanged();
        NotifyVoiceChoices();
        if (e.PropertyName == nameof(VoiceProfileItem.ProviderId) && ReferenceEquals(sender, SelectedProfile))
            OnPropertyChanged(nameof(SelectedProfileEngine));
    }
}
