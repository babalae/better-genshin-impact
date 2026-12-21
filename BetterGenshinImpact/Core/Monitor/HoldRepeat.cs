namespace BetterGenshinImpact.Core.Monitor;

/// 单个物理按键的长按计时，不补发卡顿期间错过的点击。
internal sealed class HoldRepeat
{
    /// 下一次可触发的单调时钟时间，空值表示已松手。
    private long? _next;
    /// 当前是否有待处理的长按。
    internal bool Active => _next.HasValue;
    /// 忽略操作系统的重复按下通知。
    internal void Press(long now) => _next ??= now + 300;
    /// 清除按下状态。
    internal void Release() => _next = null;
    /// 到期时最多触发一次。
    internal bool Poll(long now)
    {
        if (_next is not long due || now < due) return false;
        _next = now + 100;
        return true;
    }
}
