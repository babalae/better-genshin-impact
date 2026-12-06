using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using BetterGenshinImpact.GameTask.QuestVoice.Core.Configuration;
using BetterGenshinImpact.GameTask.QuestVoice.Core.TTS;

namespace BetterGenshinImpact.GameTask.QuestVoice.Features.TTS;

/// <summary>集中注册内置引擎；不动态加载 DLL，不持有活动会话。</summary>
public static class TtsProviderRegistry
{
    /// <summary>每个条目提供描述和每轮独立实例的构造函数。</summary>
    private static readonly (TtsProviderInfo Info, Func<ITtsProvider> Create)[] Entries =
    [
        (new("gpt-sovits", "GPT-SoVITS", new(true, true, true, false, true),
            "连接自行部署的 GPT-SoVITS（api_v2）。声线由 GPT 权重、SoVITS 权重和参考音频组成，可还原指定角色的声音。"),
            () => new GptSovitsEngine(CreateHttpClient, new ReferenceAudioSelector(), new WavProcessor())),
        (new("voicevox", "VOICEVOX", new(ServerConnection: true, PresetVoices: true, Rate: true, Pitch: true),
            "连接本机运行的 VOICEVOX 引擎，提供多种日语预设声音。使用时请遵守各声音的使用条款与署名要求。"), () => new VoicevoxTtsProvider(CreateSpeechHttpClient)),
        (new("vits-simple-api", "vits-simple-api", new(ServerConnection: true, PresetVoices: true, Rate: true, Language: true, ApiKey: true),
            "连接已部署的 vits-simple-api（支持 VITS 与 BERT-VITS2），声音 ID 形如 VITS:0。"), () => new VitsSimpleApiTtsProvider(CreateSpeechHttpClient)),
        (new("openai-speech", "OpenAI 兼容语音 API", new(ServerConnection: true, PresetVoices: true, Rate: true, Model: true, ApiKey: true, AudioFormat: true),
            "OpenAI 或兼容服务的语音接口。地址一般以 /v1/ 结尾；声音列表仅为建议，可填写服务支持的任意声音。"), () => new OpenAiSpeechTtsProvider(CreateSpeechHttpClient))
    ];

    /// <summary>页面可读列表，不暴露注册数组的修改权限。</summary>
    public static IReadOnlyList<TtsProviderInfo> Providers { get; } = Array.AsReadOnly(Entries.Select(x => x.Info).ToArray());
    /// <summary>判断持久化的引擎标识是否仍由当前版本支持。</summary>
    public static bool IsRegistered(string id) => Entries.Any(x => x.Info.Id == id);
    /// <summary>拒绝未知引擎，不能静默切换现有用户。</summary>
    public static TtsProviderInfo GetInfo(string id) => Entries.FirstOrDefault(x => x.Info.Id == id).Info
        ?? throw new VoiceException(VoiceErrorCode.Configuration, "未知 TTS 引擎：" + id);
    /// <summary>由调用者在合成完全结束后释放本轮引擎。</summary>
    public static ITtsProvider Create(string id)
    {
        GetInfo(id);
        return Entries.Single(x => x.Info.Id == id).Create();
    }
    /// <summary>新增HTTP引擎不跟随重定向，避免自定义认证头被转发到未配置的地址。</summary>
    private static HttpClient CreateSpeechHttpClient(TimeoutSettings timeouts) => new(new SocketsHttpHandler
        { ConnectTimeout = TimeSpan.FromSeconds(timeouts.ConnectSeconds), AllowAutoRedirect = false });
    /// <summary>所有 HTTP 客户端显式使用连接超时，保留系统代理。</summary>
    private static HttpClient CreateHttpClient(TimeoutSettings timeouts) => new(new SocketsHttpHandler
        { ConnectTimeout = TimeSpan.FromSeconds(timeouts.ConnectSeconds) });
}
