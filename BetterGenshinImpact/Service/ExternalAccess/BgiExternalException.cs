using System;

namespace BetterGenshinImpact.Service.ExternalAccess;

/// <summary>
/// 外部访问能力层返回给调用方的业务错误，携带稳定的机器可读错误码；HTTP 层据此返回统一错误响应与状态码。
/// </summary>
public sealed class BgiExternalException : Exception
{
    /// <summary>
    /// 创建带错误码的业务错误。
    /// </summary>
    /// <param name="code">稳定的机器可读错误码，取值见 <see cref="BgiExternalErrorCodes"/>。</param>
    /// <param name="message">可读的错误说明。</param>
    /// <param name="innerException">导致该错误的内部异常；没有时为 null。</param>
    public BgiExternalException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    /// <summary>
    /// 稳定的机器可读错误码。
    /// </summary>
    public string Code { get; }
}
