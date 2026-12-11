using System;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.QuestVoice;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.QuestVoiceTests;

/// <summary>真正运行配置校验，外置资源只写隔离测试目录。</summary>
public sealed class QuestVoiceConfigurationTests : IDisposable
{
    /// <summary>本例资源目录。</summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "QuestVoiceMigration", Guid.NewGuid().ToString("N"));

    /// <summary>
    /// 写入 GPT-SoVITS 资源和一个版本 2 角色目录（“其他角色”使用本机声线），返回指向它的配置。
    /// GPT-SoVITS 没有引擎级默认声音，声音只来自角色目录中的声线。
    /// </summary>
    private async Task<QuestVoiceConfig> CreateGptConfigAsync(string json = "{}")
    {
        Directory.CreateDirectory(_root);
        foreach (var name in new[] { "ocr.onnx", "voice.ckpt", "voice.pth", "ref.wav" })
            await File.WriteAllBytesAsync(Path.Combine(_root, name), [1]);
        var catalog = Path.Combine(_root, "routing.json");
        await File.WriteAllTextAsync(catalog, CatalogJson("voice.ckpt", "voice.pth", "ref.wav"));
        var config = JsonConvert.DeserializeObject<QuestVoiceConfig>(json)!;
        config.RoutingCatalogPath = catalog;
        return config;
    }

    /// <summary>只含一个“其他角色”声线的最小版本 2 目录。</summary>
    internal static string CatalogJson(string gpt, string sovits, string reference) => JsonConvert.SerializeObject(new
    {
        Version = 2, Game = "genshin", ProtagonistId = (string?)null, PlayerNames = Array.Empty<string>(),
        NarratorVoiceId = (string?)null, FallbackVoiceId = "voice.default", MissingVoicePolicy = "Fallback",
        Speakers = Array.Empty<object>(),
        Voices = new[] { new { Id = "voice.default", Name = "默认声线", GptWeightsPath = gpt, SovitsWeightsPath = sovits,
            ReferenceAudioPath = reference, PromptText = "参考原文", ProviderId = "gpt-sovits" } }
    });

    /// <summary>移植的生产默认值必须与来源测试使用的参数一致。</summary>
    [Fact]
    public void ContinuousDefaultsPreserveValidatedSourceTimingAndInkThreshold()
        => Assert.Equal(ContinuousFrameGateTests.Settings, QuestVoiceSessionFactory.ContinuousDefaults);

    /// <summary>旧配置缺省关闭流式，新开关沿用统一JSON持久化。</summary>
    [Fact]
    public void StreamingSwitchDefaultsOffAndRoundTripsThroughExistingConfiguration()
    {
        var legacy = JsonConvert.DeserializeObject<QuestVoiceConfig>("{}")!;
        var off = JObject.FromObject(legacy)["StreamingEnabled"];
        Assert.NotNull(off);
        Assert.False(off!.Value<bool>());
        var enabled = JsonConvert.DeserializeObject<QuestVoiceConfig>("{\"StreamingEnabled\":true}")!;
        Assert.True(JObject.Parse(JsonConvert.SerializeObject(enabled))["StreamingEnabled"]!.Value<bool>());
    }

    /// <summary>开关只进入启动时快照，完整/流式请求参数与播放方式必须一致。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamingSwitchIsFrozenIntoValidatedProtocol(bool enabled)
    {
        var config = await CreateGptConfigAsync("{\"StreamingEnabled\":" + (enabled ? "true" : "false") + "}");
        var validated = await new QuestVoiceSessionFactory(config, _root).ValidateAsync(default);
        Assert.True(validated.IsValid, validated.Detail);
        Assert.NotNull(validated.Settings!.Protocol);
        var snapshot = JObject.FromObject(validated.Settings.Protocol!);
        Assert.Equal(enabled, snapshot["StreamingMode"]!.Value<bool>());
        Assert.Equal(enabled, snapshot["StreamPlayback"]!.Value<bool>());
        JsonConvert.PopulateObject("{\"StreamingEnabled\":" + (!enabled ? "true" : "false") + "}", config);
        Assert.Equal(enabled, JObject.FromObject(validated.Settings.Protocol!)["StreamPlayback"]!.Value<bool>());
    }

    /// <summary>缺失模型和声线不能被报告为可运行。</summary>
    [Fact]
    public async Task MissingAssetsAreActionableAndNeverReportedReady()
    {
        var factory = new QuestVoiceSessionFactory(new QuestVoiceConfig(), _root);
        var result = await factory.ValidateAsync(default);
        Assert.False(result.IsValid);

        Assert.Contains("GPT", result.Detail);
    }

    /// <summary>默认位置的用户目录不得被示例覆盖；声线相对路径以目录所在文件夹为基准。</summary>
    [Fact]
    public async Task SeedPreservesUserRoutingAndSnapshotUsesCatalogRelativePaths()
    {
        Directory.CreateDirectory(_root);
        foreach (var name in new[] { "ocr.onnx", "voice.ckpt", "voice.pth", "ref.wav" })
            await File.WriteAllBytesAsync(Path.Combine(_root, name), [1]);
        var routing = Path.Combine(_root, "User", "QuestVoice", "routing.json");
        Directory.CreateDirectory(Path.GetDirectoryName(routing)!);
        var userOwned = CatalogJson("../../voice.ckpt", "../../voice.pth", "../../ref.wav");
        await File.WriteAllTextAsync(routing, userOwned);
        var factory = new QuestVoiceSessionFactory(new QuestVoiceConfig(), _root);
        var first = await factory.ValidateAsync(default);
        Assert.True(first.IsValid, first.Detail);
        Assert.NotNull(first.Settings!.Ocr);
        Assert.NotNull(first.Settings.Routing);
        var second = await factory.ValidateAsync(default);
        Assert.True(second.IsValid, second.Detail);
        Assert.Equal(userOwned, await File.ReadAllTextAsync(routing));
    }

    /// <summary>错误地址和采样时间在启动设备前被拦截。</summary>
    [Theory]
    [InlineData("file:///tmp", 150)]
    [InlineData("http://localhost:9880", 0)]
    public async Task RejectsUnsupportedEndpointOrSampling(string endpoint, int interval)
    {
        var config = await CreateGptConfigAsync();
        config.Engines["gpt-sovits"].LocalUrl = endpoint;
        config.SampleIntervalMilliseconds = interval;
        var result = await new QuestVoiceSessionFactory(config, _root).ValidateAsync(default);
        Assert.False(result.IsValid);
    }

    /// <summary>仅删除自己建立的独立测试目录。</summary>
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
