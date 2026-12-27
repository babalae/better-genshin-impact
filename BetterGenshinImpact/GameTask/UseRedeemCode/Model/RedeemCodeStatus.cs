namespace BetterGenshinImpact.GameTask.UseRedeemCode.Model;

/// <summary>
/// 一个兑换码的兑换结果，以点击“兑换”后游戏给出的提示为准。
/// </summary>
public enum RedeemCodeStatus
{
    /// <summary>
    /// 没有识别到任何已知提示，不能确定是否兑换成功。
    /// </summary>
    Unknown,

    /// <summary>
    /// 出现“兑换成功”弹窗。
    /// </summary>
    Succeeded,

    /// <summary>
    /// 该账号已经使用过。
    /// </summary>
    Used,

    /// <summary>
    /// 已过期。
    /// </summary>
    Expired,

    /// <summary>
    /// 无效的兑换码。
    /// </summary>
    Invalid,

    /// <summary>
    /// 尚未开启，之后可以再次尝试。
    /// </summary>
    NotOpen
}
