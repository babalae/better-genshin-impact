namespace BetterGenshinImpact.Service.Instance;

/// <summary>
/// 子实例上报给主实例的对外接口状态，只用于实例发现。
/// </summary>
public sealed class ExternalAccessReport
{
    /// <summary>接口的监听端口；接口不可用时为 null。</summary>
    public int? Port { get; init; }

    /// <summary>接口不可用的原因。</summary>
    public string? Message { get; init; }
}
