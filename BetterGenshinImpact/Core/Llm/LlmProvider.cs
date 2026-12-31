using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.Core.Llm;

/// <summary>用户添加的一个供应商。密钥保存在 Windows 凭据管理器，不写在这里，见 <see cref="LlmApiKeyStore"/>。</summary>
public sealed partial class LlmProvider : ObservableObject
{
    /// <summary>标识，密钥和各功能选择的模型都用它对应。</summary>
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>建立时使用的预置供应商，见 <see cref="LlmProviderPreset"/>。</summary>
    public string PresetId { get; init; } = string.Empty;

    /// <summary>使用的接口。</summary>
    public LlmApi Api { get; init; }

    /// <summary>名称，用户可以修改。</summary>
    [ObservableProperty]
    private string _name = string.Empty;

    /// <summary>服务地址。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanResetEndpoint))]
    private string _endpoint = string.Empty;

    /// <summary>用户加入的模型。</summary>
    public ObservableCollection<LlmModel> Models { get; init; } = [];

    /// <summary>建立时使用的预置供应商。</summary>
    [JsonIgnore]
    public LlmProviderPreset Preset => LlmProviderPreset.Find(PresetId);

    /// <summary>服务地址是否与预置的不同，可以恢复。</summary>
    [JsonIgnore]
    public bool CanResetEndpoint => Preset.Endpoint.Length > 0 && Endpoint != Preset.Endpoint;
}

/// <summary>供应商中的一个模型。能力以实际测试的结果为准，测试见 LlmModelCatalog。</summary>
public sealed partial class LlmModel : ObservableObject
{
    /// <summary>模型名称，与服务提供的一致。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>去掉前面的组织名称，例如 deepseek-ai/DeepSeek-V4 显示为 DeepSeek-V4，用在位置较小的地方。</summary>
    [JsonIgnore]
    public string ShortName => Name[(Name.LastIndexOf('/') + 1)..];

    /// <summary>能否调用工具；没有测试过时为 null。</summary>
    [ObservableProperty]
    private bool? _supportsTools;

    /// <summary>能否看图；没有测试过时为 null。</summary>
    [ObservableProperty]
    private bool? _supportsImages;

    /// <summary>回复时是否带有思考内容；这类模型往往要求把思考内容传回，见 <see cref="ReasoningChatClient"/>。</summary>
    [ObservableProperty]
    private bool _returnsReasoning;

    /// <summary>是否正在测试，或排队等待测试。</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isTesting;

    /// <summary>最近一次测试失败的原因；没有失败时为 null。不保存，重新打开软件后需要时再测试。</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private string? _testError;
}
