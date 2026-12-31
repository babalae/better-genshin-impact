using System.Text.Json.Serialization;

namespace BetterGenshinImpact.Core.Llm;

/// <summary>模型服务使用的接口。名称会写入配置文件，已有名称不可改动，只能新增。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LlmApi>))]
public enum LlmApi
{
    /// <summary>OpenAI 兼容接口（/chat/completions），多数服务和本机模型都支持。</summary>
    OpenAi,

    /// <summary>Anthropic 的 Messages API。</summary>
    Anthropic,

    /// <summary>
    /// 发鱼站：也是 OpenAI 兼容接口，但网关会按自己的清单重建提示词和工具，所以只能用于自动连招。地址由程序内置，不需要密钥。
    /// </summary>
    FishRelief
}
