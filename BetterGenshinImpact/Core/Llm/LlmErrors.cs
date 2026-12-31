using Anthropic.Exceptions;
using System;
using System.ClientModel;
using System.Net.Http;

namespace BetterGenshinImpact.Core.Llm;

/// <summary>把调用大模型服务时的异常转换为用户能看懂的说明。</summary>
public static class LlmErrors
{
    /// <summary>说明中保留的原始错误长度。</summary>
    private const int MaxDetailLength = 300;

    /// <summary>取得可以展示的说明。</summary>
    public static string Describe(Exception exception)
    {
        var status = GetStatus(exception);
        var reason = status switch
        {
            401 or 403 => "密钥不正确，或没有使用这个模型的权限",
            402 => "模型服务的余额不足",
            404 => "没有找到这个模型，或服务地址不正确",
            413 => "对话太长，请新开一个对话",
            429 => "请求太频繁，或模型服务的额度已用完，请稍后再试",
            >= 500 => "模型服务暂时不可用，请稍后再试",
            null when exception is HttpRequestException or ClientResultException => "连接不上模型服务，请检查网络和服务地址",
            null when exception is TimeoutException or OperationCanceledException => "模型服务没有及时回应，请稍后再试",
            _ => null
        };
        var detail = exception.Message.Trim().ReplaceLineEndings(" ");
        detail = detail.Length > MaxDetailLength ? detail[..MaxDetailLength] + "…" : detail;
        return reason is null ? detail : $"{reason}。（{detail}）";
    }

    /// <summary>取得 HTTP 状态码；没有收到响应时为 null。</summary>
    public static int? GetStatus(Exception exception) => exception switch
    {
        ClientResultException { Status: > 0 } error => error.Status,
        AnthropicApiException error => (int)error.StatusCode,
        HttpRequestException { StatusCode: { } code } => (int)code,
        _ => null
    };
}
