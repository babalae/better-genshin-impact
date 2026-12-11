using System;
using System.IO;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.QuestVoice;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.QuestVoiceTests;

/// <summary>覆盖旧配置升级、独立引擎配置和服务器路径快照。</summary>
public sealed class TtsProviderConfigurationTests : IDisposable
{
    /// <summary>每例只写自己的隔离目录。</summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MultiTts", Guid.NewGuid().ToString("N"));

    /// <summary>含已移除字段的旧配置仍可读取，默认使用 GPT-SoVITS 本地服务，且四个引擎都有缺省连接。</summary>
    [Fact]
    public void LegacyConfigLoadsWithDefaultEngines()
    {
        var config = JsonConvert.DeserializeObject<QuestVoiceConfig>(
            "{\"GptWeightsPath\":\"old.ckpt\",\"UseRemoteService\":true,\"RoutingEnabled\":false,\"ExtraProviders\":{}}")!;
        var json = JObject.FromObject(config);
        Assert.Equal("gpt-sovits", (string?)json["ProviderId"]);
        Assert.Null(json["GptWeightsPath"]);
        Assert.Null(json["UseRemoteService"]);
        Assert.False(config.Engines["gpt-sovits"].UseRemote);
        Assert.Equal("http://127.0.0.1:9880/", config.Engines["gpt-sovits"].LocalUrl);
        foreach (var id in new[] { "voicevox", "vits-simple-api", "openai-speech" }) Assert.True(config.Engines.ContainsKey(id), id);
    }

    /// <summary>普通引擎不读取 GPT 资产，运行中不受配置编辑影响。</summary>
    [Fact]
    public async Task PresetProviderNeedsNoGptAssetsAndFreezesSnapshot()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllBytesAsync(Path.Combine(_root, "ocr.onnx"), [1]);
        var config = JsonConvert.DeserializeObject<QuestVoiceConfig>(
            "{\"ProviderId\":\"openai-speech\",\"Engines\":{\"openai-speech\":{\"LocalUrl\":\"https://api.example/v1/\",\"VoiceId\":\"alloy\",\"Format\":\"mp3\"},\"gpt-sovits\":{\"LocalUrl\":\"invalid\"}},\"StreamingEnabled\":true}")!;

        var result = await new QuestVoiceSessionFactory(config, _root).ValidateAsync(default);
        Assert.True(result.IsValid, result.Detail);
        var snapshot = JObject.FromObject(result.Settings!);
        Assert.Equal("openai-speech", (string?)snapshot["Provider"]?["ProviderId"]);
        Assert.Null(result.Settings!.Routing);
        Assert.False(result.Settings.Protocol!.StreamPlayback);
        JsonConvert.PopulateObject("{\"ProviderId\":\"gpt-sovits\"}", config);
        Assert.Equal("openai-speech", (string?)JObject.FromObject(result.Settings)["Provider"]?["ProviderId"]);
    }

    /// <summary>远程资源保持服务器原文，不能要求客户端存在这些文件。</summary>
    [Fact]
    public async Task RemoteSnapshotPreservesLinuxPathsAndLocalConfiguration()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllBytesAsync(Path.Combine(_root, "ocr.onnx"), [1]);
        var catalog = Path.Combine(_root, "routing.json");
        await File.WriteAllTextAsync(catalog, QuestVoiceConfigurationTests.CatalogJson("/models/ganyu.ckpt", "/models/ganyu.pth", "/audio/ref.wav"));
        var config = JsonConvert.DeserializeObject<QuestVoiceConfig>(
            "{\"Engines\":{\"gpt-sovits\":{\"LocalUrl\":\"http://127.0.0.1:9880/\",\"RemoteUrl\":\"https://tts.example.com/api/\",\"UseRemote\":true}}}")!;
        config.RoutingCatalogPath = catalog;

        var factory = new QuestVoiceSessionFactory(config, _root);
        var result = await factory.ValidateAsync(default);
        Assert.True(result.IsValid, result.Detail);
        Assert.True(result.Settings!.Routing!.ServerSidePaths);
        Assert.Equal("https://tts.example.com/api/", result.Settings.TtsServiceUrl.AbsoluteUri);
        var voice = factory.CreateVoiceSettings(new("voice.default", "默认声线", "/models/ganyu.ckpt", "/models/ganyu.pth", "/audio/ref.wav", "你好"));
        Assert.Equal("/models/ganyu.ckpt", voice.Voice.GptWeightsPath);
        Assert.True(voice.Voice.ServerSidePaths);
        Assert.Equal("http://127.0.0.1:9880/", config.Engines["gpt-sovits"].LocalUrl);
    }

    /// <summary>清理本例拥有的目录。</summary>
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
