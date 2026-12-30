using System;

namespace BetterGenshinImpact.Service.ChildSession;

public sealed class ChildSessionConnectionFailedEventArgs(
    string message,
    int errorCode,
    int? extendedErrorCode = null,
    bool credentialRejected = false) : EventArgs
{
    public string Message { get; } = message;

    public int ErrorCode { get; } = errorCode;

    public int? ExtendedErrorCode { get; } = extendedErrorCode;

    /// <summary>
    /// 失败是否由 BetterGI 保存的登录凭据未通过验证引起。
    /// </summary>
    public bool CredentialRejected { get; } = credentialRejected;
}
