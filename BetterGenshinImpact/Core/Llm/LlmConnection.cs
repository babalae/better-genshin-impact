using Microsoft.Extensions.AI;
using System;

namespace BetterGenshinImpact.Core.Llm;

/// <summary>一个大模型连接：服务商、地址、密钥和模型。</summary>
/// <param name="Provider">服务商，取自 <see cref="LlmProvider"/>。</param>
/// <param name="Endpoint">服务地址；Anthropic 可以为空，表示官方地址。</param>
/// <param name="ApiKey">密钥；本机服务可以为空。</param>
/// <param name="Model">模型名称。</param>
public sealed record LlmConnection(string Provider, string Endpoint, string ApiKey, string Model)
{
    /// <summary>检查地址和密钥。</summary>
    /// <returns>服务地址；使用 Anthropic 官方地址时为 null。</returns>
    /// <exception cref="Exception">填写的内容不能使用，说明可以直接展示。</exception>
    public Uri? ResolveEndpoint()
    {
        Uri? endpoint = null;
        var isLoopback = false;
        if (!string.IsNullOrWhiteSpace(Endpoint))
        {
            endpoint = LlmEndpoint.Parse(Endpoint, out isLoopback);
        }
        else if (Provider != LlmProvider.Anthropic)
        {
            throw new Exception("请填写服务地址");
        }

        return string.IsNullOrWhiteSpace(ApiKey) && !isLoopback ? throw new Exception("请填写密钥") : endpoint;
    }

    /// <summary>创建客户端。</summary>
    /// <exception cref="Exception">填写的内容不能使用，说明可以直接展示。</exception>
    public IChatClient CreateClient()
    {
        var endpoint = ResolveEndpoint();
        if (string.IsNullOrWhiteSpace(Model))
        {
            throw new Exception("请填写或选择模型");
        }

        var client = LlmClientFactory.Create(Provider, endpoint, ApiKey.Trim(), Model.Trim());
        return Provider == LlmProvider.Anthropic ? client : new ReasoningChatClient(client);
    }
}
