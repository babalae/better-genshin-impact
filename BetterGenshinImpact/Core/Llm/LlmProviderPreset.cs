using System.Collections.Generic;
using System.Linq;

namespace BetterGenshinImpact.Core.Llm;

/// <summary>添加供应商时的分组。</summary>
public enum LlmProviderRegion
{
    /// <summary>国内服务。</summary>
    China,

    /// <summary>国际服务，国内多半要使用代理。</summary>
    Global,

    /// <summary>在自己电脑上运行的模型。</summary>
    Local,

    /// <summary>自己填写地址，以及只用于部分功能的服务。</summary>
    Other
}

/// <summary>
/// 预置的供应商，添加后只需要填写密钥。Gemini 没有列入：它要求传回每次工具调用的签名（thought_signature），
/// Microsoft.Extensions.AI.OpenAI 还不支持，调用工具后会报错；可以通过 OpenRouter 使用。
/// </summary>
/// <param name="Id">标识，会写入配置文件，不可改动。</param>
/// <param name="Name">名称。</param>
/// <param name="Region">分组。</param>
/// <param name="Color">标志的底色。</param>
/// <param name="Endpoint">服务地址；为空时由用户填写。</param>
/// <param name="Api">使用的接口。</param>
/// <param name="KeyPage">申请密钥的网页；没有时为 null。</param>
public sealed record LlmProviderPreset(string Id, string Name, LlmProviderRegion Region, string Color, string Endpoint = "",
    LlmApi Api = LlmApi.OpenAi, string? KeyPage = null)
{
    /// <summary>标志上的字。</summary>
    public string Initial => Name[..1].ToUpperInvariant();

    /// <summary>全部预置供应商，地址于 2026-12-31 逐个请求核对过。</summary>
    public static IReadOnlyList<LlmProviderPreset> All { get; } =
    [
        new("deepseek", "DeepSeek", LlmProviderRegion.China, "#4D6BFE", "https://api.deepseek.com", KeyPage: "https://platform.deepseek.com/api_keys"),
        new("dashscope", "阿里云百炼", LlmProviderRegion.China, "#615CED", "https://dashscope.aliyuncs.com/compatible-mode/v1", KeyPage: "https://bailian.console.aliyun.com/?tab=model#/api-key"),
        new("zhipu", "智谱", LlmProviderRegion.China, "#3859FF", "https://open.bigmodel.cn/api/paas/v4", KeyPage: "https://open.bigmodel.cn/usercenter/apikeys"),
        new("moonshot", "Kimi", LlmProviderRegion.China, "#027AFF", "https://api.moonshot.cn/v1", KeyPage: "https://platform.kimi.com/console/api-keys"),
        new("volcengine", "火山方舟", LlmProviderRegion.China, "#0E9FBC", "https://ark.cn-beijing.volces.com/api/v3", KeyPage: "https://console.volcengine.com/ark/region:ark+cn-beijing/apiKey"),
        new("minimax", "MiniMax", LlmProviderRegion.China, "#E2167E", "https://api.minimax.cn/v1", KeyPage: "https://platform.minimax.cn/console/keys"),
        new("siliconflow", "硅基流动", LlmProviderRegion.China, "#6E29F6", "https://api.siliconflow.cn/v1", KeyPage: "https://cloud.siliconflow.cn/account/ak"),
        new("tencent", "腾讯云", LlmProviderRegion.China, "#006EFF", "https://tokenhub.tencentmaas.com/v1", KeyPage: "https://console.cloud.tencent.com/tokenhub/apikey"),
        new("stepfun", "阶跃星辰", LlmProviderRegion.China, "#005AFF", "https://api.stepfun.com/v1", KeyPage: "https://platform.stepfun.com/interface-key"),
        new("modelscope", "魔搭社区", LlmProviderRegion.China, "#624AFF", "https://api-inference.modelscope.cn/v1", KeyPage: "https://modelscope.cn/my/myaccesstoken"),
        new("openai", "OpenAI", LlmProviderRegion.Global, "#10A37F", "https://api.openai.com/v1", KeyPage: "https://platform.openai.com/api-keys"),
        new("anthropic", "Anthropic", LlmProviderRegion.Global, "#D97757", LlmEndpoint.AnthropicDefaultBaseUrl, LlmApi.Anthropic, "https://platform.claude.com/settings/keys"),
        new("openrouter", "OpenRouter", LlmProviderRegion.Global, "#6467F2", "https://openrouter.ai/api/v1", KeyPage: "https://openrouter.ai/settings/keys"),
        new("xai", "xAI", LlmProviderRegion.Global, "#3F3F46", "https://api.x.ai/v1", KeyPage: "https://console.x.ai"),
        new("ollama", "Ollama", LlmProviderRegion.Local, "#52525B", "http://localhost:11434/v1"),
        new("lmstudio", "LM Studio", LlmProviderRegion.Local, "#4F46E5", "http://localhost:1234/v1"),
        new("custom", "OpenAI 兼容", LlmProviderRegion.Other, "#71717A"),
        new("custom-anthropic", "Anthropic 兼容", LlmProviderRegion.Other, "#71717A", Api: LlmApi.Anthropic),
        // 发鱼站的唯一地址来源，切换环境时只改这一处
        new("fishrelief", "FishRelief 发鱼站", LlmProviderRegion.Other, "#0EA5A4", "http://8.133.180.35:5289/v1", LlmApi.FishRelief)
    ];

    /// <summary>按标识查找；以后去掉的预置按自己填写地址处理。</summary>
    public static LlmProviderPreset Find(string id) => All.FirstOrDefault(preset => preset.Id == id) ?? All.First(preset => preset.Id == "custom");
}
