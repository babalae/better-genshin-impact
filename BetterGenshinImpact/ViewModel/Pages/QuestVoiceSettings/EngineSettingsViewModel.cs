using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.QuestVoice;
using BetterGenshinImpact.GameTask.QuestVoice.Core.Routing;
using BetterGenshinImpact.GameTask.QuestVoice.Core.TTS;
using BetterGenshinImpact.GameTask.QuestVoice.Features.TTS;
using BetterGenshinImpact.Service;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.QuestVoiceSettings;

/// <summary>
/// 一个语音引擎的设置：连接地址、默认声音、参数、连接测试和试听。4 个引擎共用本类，界面按能力显示对应设置。
/// 声线（可分配给角色的声音）在“声线”页管理，这里不重复。
/// </summary>
public partial class EngineSettingsViewModel : ObservableObject
{
    /// <summary>设置窗口宿主，提供运行状态和默认引擎。</summary>
    private readonly QuestVoiceSettingsViewModel _host;
    /// <summary>生产配置快照工厂，连接测试和试听与正式运行使用同样的解析规则。</summary>
    private readonly QuestVoiceSessionFactory _factory;
    /// <summary>试听、声音列表和连接测试经服务层发出，ViewModel 不直接访问引擎。</summary>
    private readonly QuestVoiceService _service;
    /// <summary>当前订阅的引擎配置；配置字典整体替换时重新订阅。</summary>
    private QuestVoiceEngineConfig? _observedConfig;
    /// <summary>配置每次变化都递增，迟到的异步结果不覆盖新输入对应的提示。</summary>
    private int _generation;

    /// <summary>引擎标识。</summary>
    public string ProviderId { get; }
    /// <summary>注册表提供的名称、说明和能力。</summary>
    public TtsProviderInfo Provider { get; }
    /// <summary>该引擎持久化的连接和默认声音。</summary>
    public QuestVoiceEngineConfig EngineConfig => _factory.Engine(ProviderId);

    #region 界面显隐

    /// <summary>GPT-SoVITS 有流式开关，没有引擎级默认声音。</summary>
    public bool IsGptSovits => Provider.Capabilities.VoiceAssets;
    /// <summary>有预设声音的引擎可选择默认声音并试听。</summary>
    public bool HasPresetVoices => Provider.Capabilities.PresetVoices;
    /// <summary>是否显示 API Key。</summary>
    public bool HasApiKey => Provider.Capabilities.ApiKey;
    /// <summary>是否显示模型名称。</summary>
    public bool HasModel => Provider.Capabilities.Model;
    /// <summary>是否显示音频格式。</summary>
    public bool HasAudioFormat => Provider.Capabilities.AudioFormat;
    /// <summary>是否显示合成语言。</summary>
    public bool HasLanguage => Provider.Capabilities.Language;
    /// <summary>是否显示语速。</summary>
    public bool HasRate => Provider.Capabilities.Rate;
    /// <summary>是否显示音高。</summary>
    public bool HasPitch => Provider.Capabilities.Pitch;
    /// <summary>OpenAI 兼容接口允许更大的语速范围。</summary>
    public double RateMinimum => ProviderId == "openai-speech" ? 0.25 : 0.5;
    /// <summary>语速上限。</summary>
    public double RateMaximum => ProviderId == "openai-speech" ? 4 : 2;
    /// <summary>默认声音 ID 的输入提示，按引擎说明格式。</summary>
    public string VoiceIdHint => ProviderId switch
    {
        "voicevox" => "Style ID，非负整数",
        "vits-simple-api" => "模型类型:编号，例如 VITS:0",
        _ => "服务支持的声音名称，例如 alloy"
    };
    /// <summary>OpenAI 兼容接口可解码的格式。</summary>
    public IReadOnlyList<string> AudioFormats { get; } = ["mp3", "wav", "pcm"];
    /// <summary>vits-simple-api 支持的语言。</summary>
    public IReadOnlyList<string> Languages { get; } = ["auto", "zh", "ja", "en"];

    #endregion

    /// <summary>是否为默认引擎（列表中显示“默认”标记）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SetDefaultCommand))]
    private bool _isDefault;
    /// <summary>本地地址输入；非法值只保留在输入框，不写入配置。</summary>
    [ObservableProperty] private string _localUrlDraft = "";
    /// <summary>远程地址输入；与本地地址分别保存。</summary>
    [ObservableProperty] private string _remoteUrlDraft = "";
    /// <summary>地址校验提示；为空表示输入有效。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUrlError))]
    private string _urlValidationMessage = "";
    /// <summary>连接测试结果，仅由用户点击测试更新。</summary>
    [ObservableProperty] private string _connectionStatus = "";
    /// <summary>声音列表刷新或试听的结果提示。</summary>
    [ObservableProperty] private string _statusMessage = "";
    /// <summary>正在试听，用于切换试听与停止按钮。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTest))]
    [NotifyCanExecuteChangedFor(nameof(TestVoiceCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelTestVoiceCommand))]
    private bool _isTesting;
    /// <summary>试听文本。</summary>
    [ObservableProperty] private string _testText = "你好，旅行者。欢迎来到提瓦特。";

    /// <summary>是否存在地址错误。</summary>
    public bool HasUrlError => !string.IsNullOrEmpty(UrlValidationMessage);
    /// <summary>列表副标题：当前使用的实例和地址。</summary>
    public string ActiveEndpoint => (EngineConfig.UseRemote ? "远程 · " + EngineConfig.RemoteUrl : "本地 · " + EngineConfig.LocalUrl).Trim(' ', '·');
    /// <summary>从服务读取的声音列表（OpenAI 兼容接口为本地建议）。</summary>
    public ObservableCollection<TtsVoiceInfo> Voices { get; } = [];
    /// <summary>默认声音 ID，可手动填写，不要求出现在声音列表中。</summary>
    public string VoiceId
    {
        get => EngineConfig.VoiceId;
        set { if (value is not null) EngineConfig.VoiceId = value.Trim(); }
    }
    /// <summary>声音列表中的选中项；刷新时的暂时空选择不清空已有 ID。</summary>
    public TtsVoiceInfo? SelectedVoice
    {
        get => Voices.FirstOrDefault(x => x.Id == VoiceId);
        set { if (value is not null) VoiceId = value.Id; }
    }
    /// <summary>自动配音运行、停止排空或后端状态未知时不能试听。</summary>
    public bool CanTest => !_host.Status.IsRunning && !_host.Status.IsBusy && !_host.Status.BackendUnknown && !IsTesting;

    /// <summary>订阅配置和宿主状态；构造期间不访问网络。</summary>
    public EngineSettingsViewModel(string providerId, QuestVoiceSettingsViewModel host,
        QuestVoiceSessionFactory factory, QuestVoiceService service)
    {
        ProviderId = providerId;
        Provider = TtsProviderRegistry.GetInfo(providerId);
        _host = host; _factory = factory; _service = service;
        _host.Config.PropertyChanged += OnHostConfigChanged;
        _host.PropertyChanged += OnHostChanged;
        ObserveConfig();
    }

    /// <summary>引擎配置字典被整体替换时重新订阅，并恢复地址输入框。</summary>
    private void ObserveConfig()
    {
        var current = EngineConfig;
        if (ReferenceEquals(_observedConfig, current)) return;
        if (_observedConfig is not null) _observedConfig.PropertyChanged -= OnEngineConfigChanged;
        _observedConfig = current;
        current.PropertyChanged += OnEngineConfigChanged;
        LocalUrlDraft = current.LocalUrl;
        RemoteUrlDraft = current.RemoteUrl;
        Voices.Clear();
        OnPropertyChanged(nameof(EngineConfig));
        NotifyVoice();
        OnPropertyChanged(nameof(ActiveEndpoint));
    }

    /// <summary>只关心引擎字典替换；默认引擎变化由宿主同步 IsDefault。</summary>
    private void OnHostConfigChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(QuestVoiceConfig.Engines)) ObserveConfig();
    }

    /// <summary>运行状态变化后刷新试听可用性。</summary>
    private void OnHostChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(QuestVoiceSettingsViewModel.Status)) return;
        OnPropertyChanged(nameof(CanTest));
        TestVoiceCommand.NotifyCanExecuteChanged();
    }

    /// <summary>连接参数变化使旧的测试结果和声音列表失效。</summary>
    private void OnEngineConfigChanged(object? sender, PropertyChangedEventArgs args)
    {
        Interlocked.Increment(ref _generation);
        if (args.PropertyName is nameof(QuestVoiceEngineConfig.LocalUrl) or nameof(QuestVoiceEngineConfig.RemoteUrl)
            or nameof(QuestVoiceEngineConfig.UseRemote) or nameof(QuestVoiceEngineConfig.ApiKey))
        {
            Voices.Clear();
            ConnectionStatus = "";
            OnPropertyChanged(nameof(ActiveEndpoint));
            Validate();
        }
        NotifyVoice();
    }

    /// <summary>只保存合法地址；非法输入留在输入框并提示。</summary>
    partial void OnLocalUrlDraftChanged(string value)
    {
        if (IsValidUrl(value)) EngineConfig.LocalUrl = value.Trim();
        Validate();
    }

    /// <summary>远程地址允许留空；填写时必须合法。</summary>
    partial void OnRemoteUrlDraftChanged(string value)
    {
        if (IsValidUrl(value)) EngineConfig.RemoteUrl = value.Trim();
        Validate();
    }

    /// <summary>当前使用的地址必须有效；另一个地址可以留空。</summary>
    private void Validate()
    {
        var active = EngineConfig.UseRemote ? RemoteUrlDraft : LocalUrlDraft;
        var other = EngineConfig.UseRemote ? LocalUrlDraft : RemoteUrlDraft;
        UrlValidationMessage = !IsValidUrl(active) ? "请填写 http:// 或 https:// 开头的地址（不含账号、查询参数）。"
            : !string.IsNullOrWhiteSpace(other) && !IsValidUrl(other) ? "另一个地址格式不正确，未保存。" : "";
    }

    /// <summary>与生产 HTTP Provider 的根地址规则一致：拒绝凭据、查询和片段，避免密钥写入 URL。</summary>
    internal static bool IsValidUrl(string value) => Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host) && string.IsNullOrEmpty(uri.UserInfo)
        && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);

    /// <summary>同步默认声音 ID 与下拉展示。</summary>
    private void NotifyVoice()
    { OnPropertyChanged(nameof(VoiceId)); OnPropertyChanged(nameof(SelectedVoice)); }

    /// <summary>判断异步结果是否仍对应当前配置。</summary>
    private bool IsCurrent(int generation) => generation == Volatile.Read(ref _generation);

    /// <summary>把本引擎设为默认引擎。</summary>
    [RelayCommand(CanExecute = nameof(CanSetDefault))]
    private void SetDefault() => _host.Config.ProviderId = ProviderId;

    /// <summary>已是默认引擎时不需要设置。</summary>
    private bool CanSetDefault() => !IsDefault;

    /// <summary>只读探测服务可达性，不合成、不切换权重。</summary>
    [RelayCommand]
    private async Task ProbeAsync(CancellationToken token)
    {
        if (HasUrlError) { ConnectionStatus = "请先修正服务地址。"; return; }
        var generation = Volatile.Read(ref _generation);
        ConnectionStatus = "正在连接…";
        try
        {
            var result = await _service.ProbeAsync(_factory.CreateProviderSettings(ProviderId, validateProvider: false), token);
            if (IsCurrent(generation)) ConnectionStatus = "✓ " + result;
        }
        catch (OperationCanceledException) { if (IsCurrent(generation)) ConnectionStatus = ""; }
        catch (Exception)
        {
            // 服务异常可能携带认证头或响应正文，只显示固定提示。
            if (IsCurrent(generation)) ConnectionStatus = "✗ 连接失败，请确认服务已启动、地址正确，并检查网络超时设置。";
        }
    }

    /// <summary>读取声音列表；“声线”页编辑该引擎的声线时也复用这份列表。</summary>
    [RelayCommand]
    private async Task RefreshVoicesAsync()
    {
        if (!HasPresetVoices) return;
        if (HasUrlError) { StatusMessage = "请先修正服务地址。"; return; }
        var generation = Volatile.Read(ref _generation);
        StatusMessage = "正在读取声音列表…";
        try
        {
            var voices = await _service.GetVoicesAsync(_factory.CreateProviderSettings(ProviderId, validateProvider: false));
            if (!IsCurrent(generation)) return;
            Voices.Clear();
            foreach (var voice in voices) Voices.Add(voice);
            NotifyVoice();
            StatusMessage = ProviderId == "openai-speech" ? "已列出常用声音；也可直接填写服务支持的其他声音。"
                : $"已读取 {voices.Count} 个声音。";
        }
        catch (Exception)
        {
            if (IsCurrent(generation)) StatusMessage = "读取声音失败，请先测试连接。";
        }
    }

    /// <summary>用默认声音试听，与正式会话共用互斥和播放器。</summary>
    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestVoiceAsync(CancellationToken token)
    {
        if (HasUrlError) { StatusMessage = "请先修正服务地址。"; return; }
        IsTesting = true;
        StatusMessage = "正在合成…";
        try
        {
            var profile = new RoutingVoice("engine-preview-" + ProviderId, Provider.DisplayName, "", "", "", "",
                ProviderId: ProviderId, ProviderVoiceId: VoiceId);
            await _service.TestVoiceAsync(TestText, profile, token);
            StatusMessage = "试听完成。";
        }
        catch (OperationCanceledException) { StatusMessage = "试听已停止。"; }
        // 只显示本程序给出的诊断；其他异常可能携带认证头或响应正文。
        catch (Exception exception) when (exception is VoiceException or InvalidOperationException)
        { StatusMessage = "试听失败：" + exception.Message; }
        catch (Exception) { StatusMessage = "试听失败，请检查声音 ID、服务状态和连接设置。"; }
        finally { IsTesting = false; }
    }

    /// <summary>停止当前试听；已发出的请求由引擎安全收尾。</summary>
    [RelayCommand(CanExecute = nameof(IsTesting))]
    private void CancelTestVoice() => _service.CancelTestSpeech();
}
