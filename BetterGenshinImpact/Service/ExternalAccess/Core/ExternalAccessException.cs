using System;

namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>对外操作的错误码。调用方只用它判断错误类型，说明文字可以随时调整。</summary>
public static class ExternalErrorCodes
{
    /// <summary>参数不正确。</summary>
    public const string InvalidArgument = "invalid_argument";

    /// <summary>令牌缺失或错误。</summary>
    public const string Unauthorized = "unauthorized";

    /// <summary>操作被禁止。</summary>
    public const string Forbidden = "forbidden";

    /// <summary>目标不存在。</summary>
    public const string NotFound = "not_found";

    /// <summary>当前实例不提供该操作。</summary>
    public const string NotAvailable = "not_available";

    /// <summary>地址中的实例 ID 与当前实例不符。</summary>
    public const string InstanceMismatch = "instance_mismatch";

    /// <summary>实例正在运行。</summary>
    public const string InstanceRunning = "instance_running";

    /// <summary>已有任务在运行。</summary>
    public const string Busy = "busy";

    /// <summary>截图器没有启动。</summary>
    public const string RuntimeNotRunning = "runtime_not_running";

    /// <summary>还缺用户的选择。</summary>
    public const string NeedsInput = "needs_input";

    /// <summary>需要确认后重试。</summary>
    public const string NeedsConfirm = "needs_confirm";

    /// <summary>数据已被别处修改。</summary>
    public const string RevisionConflict = "revision_conflict";

    /// <summary>当前状态下不能完成操作。</summary>
    public const string OperationFailed = "operation_failed";

    /// <summary>未预期的错误。</summary>
    public const string InternalError = "internal_error";
}

/// <summary>对外操作的失败结果，各接入方式把它转换成自己的错误格式。</summary>
/// <param name="code">错误码，取自 <see cref="ExternalErrorCodes"/>。</param>
/// <param name="message">可以直接展示给用户的中文说明。</param>
/// <param name="details">程序可读的补充信息。</param>
/// <param name="innerException">原始异常。</param>
public sealed class ExternalAccessException(string code, string message, object? details = null, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>错误码。</summary>
    public string Code { get; } = code;

    /// <summary>程序可读的补充信息。</summary>
    public object? Details { get; } = details;

    /// <summary>转换为对外的错误内容。</summary>
    public ExternalErrorDto ToDto() => new(Code, Message, Details);
}

/// <summary>对外的错误内容。</summary>
/// <param name="Code">错误码。</param>
/// <param name="Message">中文说明。</param>
/// <param name="Details">补充信息。</param>
public sealed record ExternalErrorDto(string Code, string Message, object? Details);
