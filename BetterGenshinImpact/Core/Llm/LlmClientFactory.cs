using Anthropic;
using Microsoft.Extensions.AI;
using OpenAI;
using System;
using System.ClientModel;

namespace BetterGenshinImpact.Core.Llm;

/// <summary>
/// 按服务商创建大模型客户端，AI 助手和自动连招共用。返回的客户端只负责收发，不会自动执行工具。
/// </summary>
public static class LlmClientFactory
{
    /// <summary>
    /// Anthropic 请求的默认最大输出 token 数。
    /// Anthropic SDK 自身的默认值是 1024，对多轮工具调用偏小；
    /// 且开启思考（thinking）时思考内容同样计入 max_tokens，过小会直接把这一轮截断。
    /// </summary>
    private const int AnthropicDefaultMaxOutputTokens = 8192;

    /// <summary>创建客户端。</summary>
    /// <param name="provider">服务商，取自 <see cref="LlmProvider"/>。</param>
    /// <param name="endpoint">已校验的服务地址；Anthropic 为 null 时使用官方地址。</param>
    /// <param name="apiKey">密钥，本机服务可以为空。</param>
    /// <param name="modelName">模型名称。</param>
    public static IChatClient Create(string provider, Uri? endpoint, string? apiKey, string modelName)
        => provider == LlmProvider.Anthropic
            ? CreateAnthropic(endpoint, apiKey, modelName)
            : CreateOpenAiCompatible(endpoint ?? throw new ArgumentNullException(nameof(endpoint)), apiKey, modelName);

    /// <summary>创建 OpenAI 兼容端点的客户端。</summary>
    private static IChatClient CreateOpenAiCompatible(Uri endpoint, string? apiKey, string modelName)
    {
        var options = new OpenAIClientOptions
        {
            Endpoint = endpoint,
            NetworkTimeout = TimeSpan.FromMinutes(10),
        };

        // 密钥为空时传占位符：OpenAI 客户端拒绝空密钥，而本地服务不校验该头的值
        var credential = new ApiKeyCredential(string.IsNullOrWhiteSpace(apiKey) ? "missing-api-key" : apiKey);
        return new OpenAIClient(credential, options).GetChatClient(modelName).AsIChatClient();
    }

    /// <summary>
    /// 创建 Anthropic 官方 Messages API 的客户端。
    /// 返回的客户端会把 stop_reason 映射到 ChatFinishReason（max_tokens → Length），
    /// 因此按结束原因判断输出是否被截断的做法对两个服务商同样有效。
    /// </summary>
    private static IChatClient CreateAnthropic(Uri? endpoint, string? apiKey, string modelName)
    {
        var client = new AnthropicClient
        {
            ApiKey = apiKey,

            // 地址留空时回落到官方地址；填写时去掉结尾斜杠，避免与 SDK 自行拼接的 /v1/messages 组成双斜杠
            // （此处应填服务根地址，不含 /v1）
            BaseUrl = LlmEndpoint.ResolveAnthropicBaseUrl(endpoint),
        };

        return client.AsIChatClient(modelName, AnthropicDefaultMaxOutputTokens);
    }
}
