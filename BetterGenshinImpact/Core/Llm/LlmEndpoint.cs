using System;

namespace BetterGenshinImpact.Core.Llm;

/// <summary>
/// 大模型服务地址的解析与校验，AI 助手和自动连招共用。
/// </summary>
public static class LlmEndpoint
{
    /// <summary>
    /// Anthropic 官方生产环境地址。
    /// 这里不沿用 SDK 的 ANTHROPIC_BASE_URL 环境变量回退：否则用户机器上的环境变量会在界面上看不出来的情况下
    /// 决定密钥发往哪个地址。
    /// </summary>
    public const string AnthropicDefaultBaseUrl = "https://api.anthropic.com";

    /// <summary>
    /// 解析并校验服务地址。地址非 HTTPS 且不是本机回环时直接报错：密钥会随每个请求明文发出。
    /// </summary>
    /// <param name="endpointText">用户填写的地址。</param>
    /// <param name="isLoopback">是否为本机地址，本机地址不要求 HTTPS 和密钥。</param>
    /// <param name="allowsInsecure">是否允许非 HTTPS，只用于不携带密钥的地址。</param>
    public static Uri Parse(string endpointText, out bool isLoopback, bool allowsInsecure = false)
    {
        isLoopback = false;
        Uri endpoint;
        try
        {
            endpoint = new Uri(endpointText.Trim());
        }
        catch (UriFormatException e)
        {
            throw new Exception($"LLM 服务地址无效：{endpointText}", e);
        }

        isLoopback = endpoint.Host is "localhost" or "127.0.0.1" or "::1" || endpoint.Host.StartsWith("[::1]");
        if (!allowsInsecure && endpoint.Scheme != Uri.UriSchemeHttps && !isLoopback)
        {
            throw new Exception($"LLM 服务地址必须使用 HTTPS（否则密钥将明文传输），本机回环地址除外：{endpointText}");
        }

        return endpoint;
    }

    /// <summary>
    /// 取 Anthropic 的服务根地址：SDK 会自己拼接 /v1/...，所以去掉结尾的斜杠和用户可能多写的 /v1。
    /// </summary>
    public static string ResolveAnthropicBaseUrl(Uri endpoint)
    {
        var path = endpoint.AbsolutePath.TrimEnd('/');
        path = path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? path[..^"/v1".Length] : path;
        return $"{endpoint.Scheme}://{endpoint.Authority}{path}";
    }
}
