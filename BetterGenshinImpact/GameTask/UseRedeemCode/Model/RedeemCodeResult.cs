namespace BetterGenshinImpact.GameTask.UseRedeemCode.Model;

/// <summary>
/// 一个兑换码及其兑换结果。
/// </summary>
/// <param name="Code">兑换码文本。</param>
/// <param name="Status">兑换结果。</param>
public sealed record RedeemCodeResult(string Code, RedeemCodeStatus Status)
{
    /// <summary>
    /// 结果是否已成定局：成功、已使用、已过期、无效的兑换码再试一次也不会改变，之后不必重试。
    /// </summary>
    public bool IsFinal() => Status is RedeemCodeStatus.Succeeded or RedeemCodeStatus.Used
        or RedeemCodeStatus.Expired or RedeemCodeStatus.Invalid;

    /// <summary>
    /// 结果的中文说明，用于日志和任务结果。
    /// </summary>
    public string GetStatusText() => Status switch
    {
        RedeemCodeStatus.Succeeded => "兑换成功",
        RedeemCodeStatus.Used => "已被使用",
        RedeemCodeStatus.Expired => "已过期",
        RedeemCodeStatus.Invalid => "无效",
        RedeemCodeStatus.NotOpen => "尚未开启",
        _ => "未识别到兑换结果"
    };
}
