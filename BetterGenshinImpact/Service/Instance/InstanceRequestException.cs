using System;

namespace BetterGenshinImpact.Service.Instance;

/// <summary>
/// 对方处理请求失败。
/// </summary>
/// <param name="code">错误码；执行操作失败时与对外接口的错误码相同</param>
/// <param name="message">可以直接展示的原因</param>
public sealed class InstanceRequestException(string? code, string message) : InvalidOperationException(message)
{
    /// <summary>
    /// 错误码。
    /// </summary>
    public string? Code { get; } = code;

    /// <summary>
    /// 响应表示失败时抛出异常。
    /// </summary>
    internal static void ThrowIfFailed(InstanceIpcEnvelope response)
    {
        if (response.Success != true)
        {
            throw new InstanceRequestException(response.ErrorCode, response.ErrorMessage ?? response.ErrorCode ?? "进程间请求失败。");
        }
    }
}
