using System.Linq;
using BetterGenshinImpact.GameTask.QuestVoice.Core.Routing;
using BetterGenshinImpact.GameTask.QuestVoice.Features.TTS;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

/// <summary>“声线”页的一项草稿：一个可分配给多个角色的声音，普通引擎不要求填写 GPT 专用资源。</summary>
public partial class VoiceProfileItem : ObservableObject
{
    /// <summary>载入时身份，用于保存前迁移角色和兜底引用。</summary>
    public string OriginalId { get; }
    /// <summary>声线唯一身份。</summary>
    [ObservableProperty] private string _id;
    /// <summary>声线展示名称。</summary>
    [ObservableProperty] private string _name;
    /// <summary>引擎身份的存储字段。</summary>
    private string _providerId;
    /// <summary>实例的存储字段。</summary>
    private string _instanceId;
    /// <summary>引擎声音身份的存储字段。</summary>
    private string _providerVoiceId;
    /// <summary>GPT 权重路径。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIncomplete))]
    private string _gptWeightsPath;
    /// <summary>SoVITS 权重路径。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIncomplete))]
    private string _sovitsWeightsPath;
    /// <summary>参考音频路径。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIncomplete))]
    private string _referenceAudioPath;
    /// <summary>参考音频逐字原文。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIncomplete))]
    private string _promptText;
    /// <summary>请求情绪，空白表示未指定；在“更多选项”中编辑。</summary>
    [ObservableProperty] private string _requestedEmotion;
    /// <summary>参考音频情绪，空白表示未指定；在“更多选项”中编辑。</summary>
    [ObservableProperty] private string _referenceEmotion;

    // 以下三个属性绑定下拉列表：列表刷新或切换选中项时推回的暂时 null 被忽略，不丢失已填写的值。
    /// <summary>注册表中的引擎身份。</summary>
    public string ProviderId
    {
        get => _providerId;
        set
        {
            if (value is null || !SetProperty(ref _providerId, value)) return;
            OnPropertyChanged(nameof(UsesGptAssets));
            OnPropertyChanged(nameof(EngineName));
            OnPropertyChanged(nameof(IsIncomplete));
        }
    }
    /// <summary>实例：空表示跟随引擎设置，local 本地，remote 远程。</summary>
    public string InstanceId { get => _instanceId; set { if (value is not null) SetProperty(ref _instanceId, value); } }
    /// <summary>引擎自己的声音身份（VOICEVOX Style ID、OpenAI voice 等），空表示使用引擎默认声音。</summary>
    public string ProviderVoiceId { get => _providerVoiceId; set { if (value is not null) SetProperty(ref _providerVoiceId, value); } }

    /// <summary>只为具有资源能力的引擎（GPT-SoVITS）展示权重和参考音频。</summary>
    public bool UsesGptAssets => TtsProviderRegistry.Providers.FirstOrDefault(x => x.Id == ProviderId)?.Capabilities.VoiceAssets == true;
    /// <summary>GPT-SoVITS 声线尚未填完权重、参考音频或参考文字；可以保存，但运行时不可用。</summary>
    public bool IsIncomplete => UsesGptAssets && new[] { GptWeightsPath, SovitsWeightsPath, ReferenceAudioPath, PromptText }
        .Any(string.IsNullOrWhiteSpace);
    /// <summary>列表中显示的引擎名称；未知引擎显示原始标识。</summary>
    public string EngineName => TtsProviderRegistry.Providers.FirstOrDefault(x => x.Id == ProviderId)?.DisplayName ?? ProviderId;

    /// <summary>从不可变目录条目创建草稿。</summary>
    public VoiceProfileItem(RoutingVoice voice)
    {
        OriginalId = _id = voice.Id; _name = voice.Name;
        _providerId = voice.ProviderId; _instanceId = voice.InstanceId ?? "";
        _providerVoiceId = voice.ProviderVoiceId ?? "";
        _gptWeightsPath = voice.GptWeightsPath; _sovitsWeightsPath = voice.SovitsWeightsPath;
        _referenceAudioPath = voice.ReferenceAudioPath; _promptText = voice.PromptText;
        _requestedEmotion = voice.RequestedEmotion ?? ""; _referenceEmotion = voice.ReferenceEmotion ?? "";
    }

    /// <summary>生成独立不可变试听或保存对象。</summary>
    public RoutingVoice Build() => new(Id.Trim(), Name.Trim(), GptWeightsPath.Trim(), SovitsWeightsPath.Trim(),
        ReferenceAudioPath.Trim(), PromptText, Optional(RequestedEmotion), Optional(ReferenceEmotion),
        ProviderId, Optional(InstanceId), Optional(ProviderVoiceId));

    /// <summary>可选字段不输出空字符串。</summary>
    private static string? Optional(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
