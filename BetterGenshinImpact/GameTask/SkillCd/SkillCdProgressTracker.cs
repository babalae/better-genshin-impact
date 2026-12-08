using System;

namespace BetterGenshinImpact.GameTask.SkillCd;

/// <summary>
/// 单个槽位的技能 CD 显示数据
/// </summary>
/// <param name="Remaining">剩余秒数；NaN 表示未知</param>
/// <param name="Total">本轮冷却的总时长，小于等于 0 表示不知道总时长</param>
public readonly record struct SkillCdSlot(double Remaining, double Total)
{
    /// <summary>
    /// 是否未知（识别不到 CD）
    /// </summary>
    public bool IsUnknown => double.IsNaN(Remaining);

    /// <summary>
    /// 已冷却的比例：0 为刚释放，1 为就绪；未知或不知道总时长时为 0
    /// </summary>
    public double Progress => IsUnknown || Total <= 0 ? 0 : Math.Clamp(1 - Remaining / Total, 0, 1);
}

/// <summary>
/// 技能 CD 进度跟踪：CD 数据只有剩余秒数，这里记录每个槽位本轮冷却的总时长，供进度条换算比例。
/// 每个显示来源（冷却提示触发器、自动连招）各持有一个实例，只在其刷新线程上使用
/// </summary>
public sealed class SkillCdProgressTracker
{
    /// <summary>
    /// 剩余时间比上一次回升超过该值（秒）时视为重新释放了战技，开始新一轮冷却
    /// </summary>
    private const double RecastThresholdSeconds = 0.5;

    /// <summary>
    /// 各槽位本轮冷却的总时长，0 表示当前不在冷却中
    /// </summary>
    private readonly double[] _totals = new double[SkillCdOverlayLayout.SlotCount];

    /// <summary>
    /// 各槽位上一次的剩余秒数
    /// </summary>
    private readonly double[] _lastRemaining = new double[SkillCdOverlayLayout.SlotCount];

    /// <summary>
    /// 按最新的剩余 CD 更新各槽位的总时长并生成显示数据
    /// </summary>
    /// <param name="slotCds">固定 4 槽的剩余秒数：null 不显示；NaN 表示未知；其余为剩余秒数，小于等于 0 为就绪</param>
    /// <param name="knownTotal">按槽位查询角色已知的冷却时长（自定义规则、手动配置或默认配置），只在新一轮冷却开始时调用</param>
    public SkillCdSlot?[] Track(double?[] slotCds, Func<int, double?>? knownTotal = null)
    {
        var slots = new SkillCdSlot?[SkillCdOverlayLayout.SlotCount];
        for (var i = 0; i < slots.Length && i < slotCds.Length; i++)
        {
            var cd = slotCds[i];

            // 1. 不显示、未知或就绪：结束本轮冷却
            if (cd == null || double.IsNaN(cd.Value) || cd.Value <= 0)
            {
                _totals[i] = 0;
                _lastRemaining[i] = 0;
                slots[i] = cd == null ? null : new SkillCdSlot(double.IsNaN(cd.Value) ? double.NaN : 0, 0);
                continue;
            }

            // 2. 冷却中：此前不在冷却或剩余时间明显回升，视为新一轮冷却。
            // 冷却提示是切人后才识别到剩余 CD，第一次看到的往往不是完整冷却，所以优先取角色已知的冷却时长
            var remaining = cd.Value;
            if (_totals[i] <= 0 || remaining > _lastRemaining[i] + RecastThresholdSeconds)
            {
                var known = knownTotal?.Invoke(i);
                _totals[i] = known is { } value && double.IsFinite(value) ? Math.Max(remaining, value) : remaining;
            }
            else if (remaining > _totals[i])
            {
                // 识别修正后剩余时间超过记录的总时长，以识别值为准
                _totals[i] = remaining;
            }

            _lastRemaining[i] = remaining;
            slots[i] = new SkillCdSlot(remaining, _totals[i]);
        }

        return slots;
    }

    /// <summary>
    /// 清空全部槽位的冷却记录
    /// </summary>
    public void Reset()
    {
        Array.Clear(_totals);
        Array.Clear(_lastRemaining);
    }
}
