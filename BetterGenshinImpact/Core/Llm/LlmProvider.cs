using System;

namespace BetterGenshinImpact.Core.Llm;

/// <summary>
/// 大模型服务的接口类型。取值会写入配置文件，已有取值不可改动，只能新增。
/// </summary>
public static class LlmProvider
{
    /// <summary>OpenAI 兼容接口（/chat/completions），可以指向任意兼容服务或本机模型。</summary>
    public const string OpenAiCompatible = "openai";

    /// <summary>Anthropic 官方 Messages API。</summary>
    public const string Anthropic = "anthropic";

    /// <summary>把配置中的取值收敛到受支持的集合，未知取值按 OpenAI 兼容接口处理。</summary>
    public static string Normalize(string? provider)
        => Anthropic.Equals(provider, StringComparison.OrdinalIgnoreCase) ? Anthropic : OpenAiCompatible;
}
