using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoPathing.Unstuck;

/// <summary>
/// 脱困动作的种类
/// </summary>
public enum UnstuckManeuverKind
{
    /// <summary>朝目标前进并跳跃</summary>
    JumpForward,

    /// <summary>近绕</summary>
    NearDetour,

    /// <summary>远绕</summary>
    FarDetour,

    /// <summary>沿走过的轨迹退回，换角度接近</summary>
    Retreat
}

/// <summary>
/// 一个脱困动作
/// </summary>
/// <param name="Kind">种类</param>
/// <param name="Side">方向，-1 为左，1 为右，0 为不偏转</param>
/// <param name="Scale">绕行距离的倍数</param>
public record UnstuckManeuver(UnstuckManeuverKind Kind, int Side = 0, double Scale = 1)
{
    /// <summary>用于日志的名称</summary>
    public string DisplayName => Kind switch
    {
        UnstuckManeuverKind.JumpForward => "跳跃直行",
        UnstuckManeuverKind.NearDetour => $"{SideName}近绕",
        UnstuckManeuverKind.FarDetour => $"{SideName}远绕",
        _ => $"退回后{SideName}绕行"
    };

    /// <summary>方向名称</summary>
    private string SideName => Side < 0 ? "左侧" : "右侧";
}

/// <summary>
/// 一个路径点的卡点记录，只在一次路线执行期间有效
/// </summary>
/// <param name="position">卡住的位置</param>
public class StuckRecord(Point2f position)
{
    /// <summary>卡住的位置</summary>
    public Point2f Position { get; } = position;

    /// <summary>有效的动作，没有成功过时为 null</summary>
    public UnstuckManeuver? Winner { get; set; }

    /// <summary>是否有一次脱困以失败结束</summary>
    public bool HasFailed { get; set; }
}

/// <summary>
/// 决定依次尝试哪些脱困动作。不使用随机数，相同情况得到相同结果
/// </summary>
public static class UnstuckPlanner
{
    /// <summary>给出按顺序尝试的动作</summary>
    /// <param name="canJump">能否跳跃。飞行、游泳和意外攀爬时不能</param>
    /// <param name="record">这个卡点的记录</param>
    public static IReadOnlyList<UnstuckManeuver> Plan(bool canJump, StuckRecord record)
    {
        // 上次全部失败：近处已经试过。上次通常来不及退回，因此先退回换角度，再绕得更远
        if (record is { Winner: null, HasFailed: true })
        {
            return
            [
                new UnstuckManeuver(UnstuckManeuverKind.Retreat, 1, UnstuckOptions.RetryScale),
                new UnstuckManeuver(UnstuckManeuverKind.FarDetour, 1, UnstuckOptions.RetryScale),
                new UnstuckManeuver(UnstuckManeuverKind.FarDetour, -1, UnstuckOptions.RetryScale)
            ];
        }

        // 近绕先左后右，此时人在右侧，因此远绕先右后左，减少来回横跨的时间
        var plan = new List<UnstuckManeuver>
        {
            new(UnstuckManeuverKind.JumpForward),
            new(UnstuckManeuverKind.NearDetour, -1),
            new(UnstuckManeuverKind.NearDetour, 1),
            new(UnstuckManeuverKind.FarDetour, 1),
            new(UnstuckManeuverKind.FarDetour, -1),
            new(UnstuckManeuverKind.Retreat, -1)
        };

        // 有成功过的动作时优先使用
        if (record.Winner is { } winner)
        {
            plan.Remove(winner);
            plan.Insert(0, winner);
        }

        return plan.Where(m => canJump || m.Kind != UnstuckManeuverKind.JumpForward).ToList();
    }
}
