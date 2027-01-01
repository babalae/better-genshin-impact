using Microsoft.Extensions.AI;
using System;

namespace BetterGenshinImpact.Core.Llm;

/// <summary>一个大模型连接：接口、地址、密钥和模型。</summary>
/// <param name="Api">使用的接口。</param>
/// <param name="Endpoint">服务地址。</param>
/// <param name="ApiKey">密钥；本机服务和发鱼站可以为空。</param>
/// <param name="Model">模型名称；只获取模型列表时可以为空。</param>
public sealed record LlmConnection(LlmApi Api, string Endpoint, string ApiKey, string Model)
{
    /// <summary>模型回复时是否带有思考内容，见 <see cref="LlmModel.ReturnsReasoning"/>。</summary>
    public bool ReturnsReasoning { get; init; }

    /// <summary>检查地址和密钥。</summary>
    /// <returns>服务地址。</returns>
    /// <exception cref="Exception">填写的内容不能使用，说明可以直接展示。</exception>
    public Uri ResolveEndpoint()
    {
        if (string.IsNullOrWhiteSpace(Endpoint))
        {
            throw new Exception("请填写服务地址");
        }

        // 发鱼站不携带密钥，所以允许不加密的地址
        var isFishRelief = Api == LlmApi.FishRelief;
        var endpoint = LlmEndpoint.Parse(Endpoint, out var isLoopback, allowsInsecure: isFishRelief);
        return string.IsNullOrWhiteSpace(ApiKey) && !isLoopback && !isFishRelief ? throw new Exception("请填写密钥") : endpoint;
    }

    /// <summary>创建客户端。</summary>
    /// <exception cref="Exception">填写的内容不能使用，说明可以直接展示。</exception>
    public IChatClient CreateClient()
    {
        var client = LlmClientFactory.Create(Api, ResolveEndpoint(), ApiKey.Trim(), Model);
        return Api switch
        {
            LlmApi.OpenAi => new ReasoningChatClient(client, ReturnsReasoning),
            LlmApi.Anthropic => new ToolCallIdChatClient(client),
            _ => client
        };
    }
}
