namespace BetterGenshinImpact.Service.ExternalAccess.Models;

/// <summary>
/// 外部访问接口的统一错误响应。
/// </summary>
public sealed class BgiErrorDto
{
    /// <summary>
    /// 稳定的机器可读错误码，例如 invalid_request、item_not_found、plan_not_found、unauthorized；客户端按它判断错误类型。
    /// </summary>
    public required string Code { get; init; }

    /// <summary>
    /// 可读的错误说明，供人查看，不保证跨版本稳定。
    /// </summary>
    public required string Error { get; init; }
}
