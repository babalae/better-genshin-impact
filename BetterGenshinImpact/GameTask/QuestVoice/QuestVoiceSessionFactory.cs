using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.QuestVoice.Core.Configuration;
using BetterGenshinImpact.GameTask.QuestVoice.Core.Routing;
using BetterGenshinImpact.GameTask.QuestVoice.Core.TTS;
using BetterGenshinImpact.GameTask.QuestVoice.Features.Audio;
using BetterGenshinImpact.GameTask.QuestVoice.Features.Continuous;
using BetterGenshinImpact.GameTask.QuestVoice.Features.OCR;
using BetterGenshinImpact.GameTask.QuestVoice.Features.Routing;
using BetterGenshinImpact.GameTask.QuestVoice.Features.TTS;
using NAudio.Wave;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.ONNX;
using Serilog;
using BetterGenshinImpact.GameTask.QuestVoice.Features.Diagnostics;
using Newtonsoft.Json;

namespace BetterGenshinImpact.GameTask.QuestVoice;

/// <summary>把 BetterGI 持久化配置转换为原业务核心快照，不依赖 WinUI 或源仓库。</summary>
public sealed class QuestVoiceSessionFactory(QuestVoiceConfig config, string programDirectory,
    OcrFactory? ocr = null, InferenceRuntimeService? runtime = null) : IQuestVoiceSessionFactory
{
    /// <summary>全局 OCR 工厂，自动配音直接使用它的模型和推理设置；只有组件测试可以为空。</summary>
    private readonly OcrFactory? _ocr = ocr;
    /// <summary>全局推理运行时，用于诊断显示 OCR 实际设备；只有组件测试可以为空。</summary>
    private readonly InferenceRuntimeService? _runtime = runtime;
    /// <summary>沿用来源项目经过验证的稳定窗口和差分参数。</summary>
    public static ContinuousSettings ContinuousDefaults { get; } = new(350, 3, 1500, 600, 2000, 256, 32, .01);
    /// <summary>每次Create生成独立计数器，Service仅观察当前运行会话。</summary>
    public QuestVoiceMetrics Metrics { get; private set; } = new();
    /// <summary>部署与诊断资源所在目录。</summary>
    public string ConfigurationDirectory => Path.Combine(programDirectory, "User", "QuestVoice");
    /// <summary>管理器读取实际选择的目录，不依赖当前进程工作目录。</summary>
    public string RoutingCatalogPath => Resolve(config.RoutingCatalogPath);
    /// <summary>未指定实例的 GPT 声线跟随 GPT-SoVITS 引擎当前的本地/远程选择。</summary>
    public bool RoutingServerSidePaths => Engine("gpt-sovits").UseRemote;
    /// <summary>序列化首次资源部署，避免并发检查读取半份示例。</summary>
    private readonly SemaphoreSlim _resourceGate = new(1, 1);
    /// <summary>本次设置的规范化路径，不依赖进程工作目录。</summary>
    private string Resolve(string path) => Path.GetFullPath(path, programDirectory);
    /// <summary>旧配置仍引用已移除引擎时回退到 GPT-SoVITS，避免升级后无法启动。</summary>
    private string SelectedProviderId => TtsProviderRegistry.IsRegistered(config.ProviderId) ? config.ProviderId : "gpt-sovits";

    /// <summary>只创建缺失的示例，不覆盖用户编辑的外置映射或布局。</summary>
    public async Task EnsureResourcesAsync(CancellationToken token)
    {
        await _resourceGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(ConfigurationDirectory);
            foreach (var (resource, name) in new[] { ("auto-scene.json", "auto-scene.json"), ("routing.example.json", "routing.json") })
            {
                var path = Path.Combine(ConfigurationDirectory, name);
                if (File.Exists(path)) continue;
                await using var input = typeof(QuestVoiceSessionFactory).Assembly.GetManifestResourceStream(
                    "BetterGenshinImpact.Resources.QuestVoice." + resource)
                    ?? throw new InvalidOperationException("缺少内嵌的 QuestVoice 布局资源：" + resource);
                var temporary = path + ".seed-" + Guid.NewGuid().ToString("N");
                try
                {
                    await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                        4096, FileOptions.Asynchronous))
                        await input.CopyToAsync(output, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    try { File.Move(temporary, path, overwrite: false); }
                    catch (IOException) when (File.Exists(path)) { /* 另一实例已完成部署，不覆盖。 */ }
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
        }
        finally { _resourceGate.Release(); }
    }

    /// <summary>校验地址、采样、文件和角色目录引用；不声称已经连接 TTS 或运行 OCR。</summary>
    public async Task<QuestVoiceValidation> ValidateAsync(CancellationToken token)
    {
        var errors = new List<string>();
        var routingSummary = "所有角色使用默认引擎的默认声音。";
        try
        {
            token.ThrowIfCancellationRequested();
            await EnsureResourcesAsync(token).ConfigureAwait(false);
            var settings = CreateTtsSettings();
            var capabilities = TtsProviderRegistry.GetInfo(settings.Provider!.ProviderId).Capabilities;
            if (config.SampleIntervalMilliseconds is < 50 or > 500)
                errors.Add("捕获采样间隔必须为 50～500 毫秒。");

            // 启动时创建不可变快照，运行中编辑配置不会改变某一轮的声线或布局。
            // OCR 直接使用 BetterGI 全局 OCR 的模型设置，不需要用户准备模型文件；这里只保留配音自己的接受阈值。
            var ocr = new OcrSettings();
            var scene = new SceneSettings(Path.Combine(ConfigurationDirectory, "auto-scene.json"));
            await new SceneCatalog().LoadAsync(scene.CatalogPath, token).ConfigureAwait(false);
            // 角色目录始终启用：分配了声线的角色按声线朗读，其余角色使用“其他角色”声线或默认引擎的默认声音。
            RoutingSettings? routing = null;
            var selectedRouting = new RoutingSettings(RoutingCatalogPath, RoutingServerSidePaths);
            var catalog = (await new SpeakerCatalogLoader().LoadAsync(selectedRouting.CatalogPath, token, selectedRouting.ServerSidePaths).ConfigureAwait(false)).Catalog;
            // 未经设置窗口保存过的旧示例目录（版本 1）在普通引擎下保持固定声音；保存后升级为版本 2 即启用角色声线。
            if (capabilities.VoiceAssets || catalog.Version >= 2) routing = selectedRouting;
            if (routing is not null)
            {
                var fallbackName = catalog.Voices.FirstOrDefault(v => string.Equals(v.Id, catalog.FallbackVoiceId, StringComparison.OrdinalIgnoreCase))?.Name;
                routingSummary = $"角色 {catalog.Speakers.Count} 个，声线 {catalog.Voices.Count} 个；其他角色：{fallbackName ?? "默认引擎的默认声音"}";
                // GPT-SoVITS 没有引擎级默认声音，必须为“其他角色”指定一个声线。
                if (catalog.FallbackVoiceId is null && capabilities.VoiceAssets)
                    errors.Add("GPT-SoVITS 没有默认声音：请在设置「角色」页为“其他角色”选择一个声线。");
                foreach (var binding in catalog.Voices)
                {
                    // Provider 参数和资源分别校验；普通声音不读取 GPT 权重。
                    try { CreateVoiceSettings(binding); }
                    catch (Exception exception) { errors.Add($"声线 {binding.Name}：{exception.Message}"); }
                    var reason = await RoutingVoiceAssets.UnavailableAsync(binding, token, selectedRouting.ServerSidePaths).ConfigureAwait(false);
                    if (reason is not null && (catalog.MissingVoicePolicy == MissingVoicePolicy.Fail
                        || string.Equals(binding.Id, catalog.FallbackVoiceId, StringComparison.OrdinalIgnoreCase)))
                        errors.Add($"声线 {binding.Name}：{reason}");
                }
            }
            settings = settings with { Ocr = ocr, Scene = scene, Routing = routing };
            if (routing is not null) settings = settings with { Protocol = settings.Protocol! with
                { StreamingMode = config.StreamingEnabled, StreamPlayback = config.StreamingEnabled } };
            return new(errors.Count == 0, errors.Count == 0
                ? "配置检查通过；语音合成和播放请通过试听或实际运行确认。"
                : string.Join(Environment.NewLine, errors), routingSummary, settings);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            errors.Add(exception.Message);
            return new(false, string.Join(Environment.NewLine, errors), routingSummary, null);
        }
    }

    /// <summary>仅构造 TTS 快照，测试语音不要求 OCR 模型或截图环境。</summary>
    public AppSettings CreateTtsSettings(bool validateProvider = true) => CreateProviderSettings(SelectedProviderId, validateProvider);

    /// <summary>指定引擎当前实例和默认声音的快照，供连接测试和试听使用，不改变默认引擎。</summary>
    public AppSettings CreateProviderSettings(string providerId, bool validateProvider = true) =>
        CreateTtsSettings(providerId, CurrentInstance(providerId), Engine(providerId).VoiceId, validateProvider);

    /// <summary>资源草稿验证使用与运行时一致的相对路径基准。</summary>
    public string ProgramDirectory => programDirectory;

    /// <summary>读取引擎的连接和默认声音；缺省条目在配置加载时已补齐，未知引擎返回空白设置而不改写配置。</summary>
    public QuestVoiceEngineConfig Engine(string providerId) =>
        config.Engines.GetValueOrDefault(providerId) ?? new QuestVoiceEngineConfig();

    /// <summary>引擎当前选择的实例：支持服务连接且打开“使用远程服务”时为 remote。</summary>
    private string CurrentInstance(string providerId) =>
        TtsProviderRegistry.GetInfo(providerId).Capabilities.ServerConnection && Engine(providerId).UseRemote ? "remote" : "local";

    /// <summary>为一个明确 Provider/实例构造快照，不改写用户配置或另一实例的路径。</summary>
    private AppSettings CreateTtsSettings(string providerId, string instanceId, string providerVoiceId, bool validateProvider,
        VoiceBinding? binding = null)
    {
        var info = TtsProviderRegistry.GetInfo(providerId);
        if (instanceId is not ("local" or "remote") || (!info.Capabilities.ServerConnection && instanceId == "remote"))
            throw new VoiceException(VoiceErrorCode.Configuration, "所选声线引用了未配置的服务实例：" + instanceId);
        var remote = info.Capabilities.ServerConnection && instanceId == "remote";
        var engine = Engine(providerId);
        var address = remote ? engine.RemoteUrl : engine.LocalUrl;
        if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https"))
            throw new VoiceException(VoiceErrorCode.Configuration, $"{info.DisplayName}：请填写有效的 HTTP/HTTPS 服务地址。");
        endpoint = new Uri(endpoint.AbsoluteUri.TrimEnd('/') + "/");
        // GPT 资产只来自声线；没有声线时（连接测试、无“其他角色”声线）为空，由校验提示用户指定。
        var voice = info.Capabilities.VoiceAssets && binding is not null
            ? new VoiceSettings(binding.Name, binding.GptWeightsPath, binding.SovitsWeightsPath,
                binding.References.FirstOrDefault()?.Path ?? "", binding.References.FirstOrDefault()?.PromptText ?? "", ServerSidePaths: remote)
            : new VoiceSettings(info.DisplayName, "", "", "", "", ServerSidePaths: remote);
        var streaming = info.Capabilities.Streaming && config.StreamingEnabled;
        var providerReference = new TtsProviderSettings(info.Id, remote ? "remote" : "local", providerVoiceId);
        voice = voice with { Provider = providerReference };
        var settings = new AppSettings(programDirectory, endpoint,
            new(config.ConnectTimeoutSeconds, config.RequestTimeoutSeconds, config.SynthesisTimeoutSeconds), voice,
            new(ConfigurationDirectory),
            Protocol: new(StreamingMode: streaming, StreamPlayback: streaming),
            Provider: providerReference,
            Extra: info.Capabilities.VoiceAssets ? null : new(engine.Language, engine.Model, engine.Format, engine.ApiKey, engine.Rate, engine.Pitch));
        using var provider = TtsProviderRegistry.Create(info.Id);
        if (validateProvider) provider.Validate(settings);
        return settings;
    }

    /// <summary>指定 profile 的实例与声音快照，供运行时和试听复用。</summary>
    public AppSettings CreateVoiceSettings(RoutingVoice profile, bool validateProvider = true)
        => ResolveVoiceSettings(RoutingVoiceAssets.Snapshot(profile), validateProvider);

    /// <summary>绑定只携带声音引用和资产；连接、超时、语言等继续来自实例设置。</summary>
    private AppSettings ResolveVoiceSettings(VoiceBinding binding, bool validateProvider = true)
    {
        var reference = binding.Provider;
        var providerId = reference?.ProviderId ?? SelectedProviderId;
        var capabilities = TtsProviderRegistry.GetInfo(providerId).Capabilities;
        var instance = string.IsNullOrWhiteSpace(reference?.InstanceId) ? CurrentInstance(providerId) : reference.InstanceId;
        // 声线未指定声音时使用引擎设置中的默认声音。
        var voiceId = string.IsNullOrWhiteSpace(reference?.VoiceId) ? Engine(providerId).VoiceId : reference.VoiceId;
        var settings = CreateTtsSettings(providerId, instance, voiceId, validateProvider, binding);
        if (!capabilities.VoiceAssets) return settings;
        var audio = binding.References.FirstOrDefault();
        return settings with { Voice = settings.Voice with
        {
            Name = binding.Name, GptWeightsPath = binding.GptWeightsPath, SovitsWeightsPath = binding.SovitsWeightsPath,
            ReferenceAudioPath = audio?.Path ?? "", PromptText = audio?.PromptText ?? "", ReferenceEmotion = audio?.Emotion
        } };
    }

    /// <summary>克隆启动配置后创建分派器，运行期间 UI 编辑不会改变地址或实例。</summary>
    public ITtsProvider CreateRoutingProvider()
    {
        var frozenConfig = JsonConvert.DeserializeObject<QuestVoiceConfig>(JsonConvert.SerializeObject(config))!;
        var frozen = new QuestVoiceSessionFactory(frozenConfig, programDirectory);
        return new RoutedTtsProvider(binding => frozen.ResolveVoiceSettings(binding), TtsProviderRegistry.GetInfo(frozen.SelectedProviderId));
    }

    /// <summary>资源按会话拥有，发生部分创建失败时立刻释放已经创建的资源。</summary>
    public async Task<IQuestVoiceSession> CreateAsync(CancellationToken token)
    {
        var validation = await ValidateAsync(token).ConfigureAwait(false);
        if (!validation.IsValid || validation.Settings is null) throw new InvalidOperationException(validation.Detail);
        // 直接使用全局 OCR：模型跟随“OCR 配置”和游戏语言，设备跟随“硬件加速”；这里不另建模型，也不另选设备。
        var globalOcr = _ocr ?? throw new InvalidOperationException("全局 OCR 不可用：OCR 服务尚未初始化。");
        var inferenceRuntime = _runtime ?? throw new InvalidOperationException("全局 OCR 不可用：推理运行时尚未初始化。");
        var scratch = Path.Combine(ConfigurationDirectory, "cache", Guid.NewGuid().ToString("N"));
        var settings = validation.Settings with { Output = new(Path.Combine(scratch, "audio")) };
        var engine = settings.Routing is not null ? CreateRoutingProvider() : TtsProviderRegistry.Create(settings.Provider!.ProviderId);
        var metrics = Metrics = new QuestVoiceMetrics();
        var ocr = new QuestVoiceOcrEngine(globalOcr, inferenceRuntime, metrics);
        var player = new WasapiAudioPlayer(() => new WasapiOut());
        try
        {
            var catalog = new SceneCatalog();
            var selector = new GenshinSceneSelector(catalog);
            var images = new ImageOcrService(new ImagePreprocessor(), ocr, metrics);
            var logger = QuestVoiceLog.Diagnostic.ForContext("SourceContext", "QuestVoice");
            var routing = new VoiceRoutingService(new SpeakerCatalogLoader(), new SpeakerRouter(), logger);
            // P0 与 P1 必须共享当前选中章节的严格 CHS/JP 节点映射，否则实时 OCR 永远拿不到
            // ScriptNodeKey，既无法切换到日语原文，也无法命中 P1 已生成的 WAV。
            var scriptMapper = await QuestVoiceScriptMapper.TryLoadAsync(config, programDirectory, token).ConfigureAwait(false);
            if (config.SelectedChapterIds.Length > 0 && scriptMapper is null)
                logger.Warning("QuestVoice script mapper unavailable; live synthesis will fall back to OCR text");
            var voice = new ContinuousVoiceSession(settings, engine, new WavProcessor(), new AudioArtifactStore(), player, routing, logger,
                scriptMapper, Path.Combine(ConfigurationDirectory, "cache", "pre-synthesis"));
            var frames = new ContinuousFrameSession(ContinuousDefaults,
                new ContinuousFrameInspector(ContinuousDefaults, settings.Scene!, catalog, selector),
                new ContinuousFrameRecognizer(images, settings), voice, logger, metrics);
            return new QuestVoiceSession(frames, voice, engine, ocr, player, scratch);
        }
        catch { player.Dispose(); ocr.Dispose(); engine.Dispose(); throw; }
    }
}
