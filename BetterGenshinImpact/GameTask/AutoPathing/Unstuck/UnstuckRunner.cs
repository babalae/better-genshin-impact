using System;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoPathing.Unstuck;

/// <summary>
/// 一次脱困的结果
/// </summary>
public enum UnstuckResult
{
    /// <summary>已绕过障碍，可以继续追踪</summary>
    Success,

    /// <summary>途中已到达路径点</summary>
    Arrived,

    /// <summary>全部动作无效或超时</summary>
    Failed
}

/// <summary>
/// 依次执行脱困动作，每个动作都以“比卡住时更靠近目标”验证是否有效。
/// 坐标轴与地图图像一致，单位为游戏坐标
/// </summary>
/// <param name="mover">游戏操作</param>
/// <param name="target">路径点坐标</param>
/// <param name="trail">走过的轨迹</param>
/// <param name="isClimbWaypoint">路径点的移动方式是否为攀爬</param>
/// <param name="logger">日志</param>
public class UnstuckRunner(IUnstuckMover mover, Point2f target, MovementTrail trail, bool isClimbWaypoint, ILogger logger)
{
    /// <summary>
    /// 一段行走结束的原因
    /// </summary>
    private enum WalkEnd
    {
        /// <summary>走满时间</summary>
        Completed,

        /// <summary>满足提前结束的条件</summary>
        Reached,

        /// <summary>到达路径点</summary>
        Arrived,

        /// <summary>几乎没动、持续攀爬或进入水中</summary>
        Obstructed,

        /// <summary>攀爬路径点重新进入攀爬状态</summary>
        ClimbResumed,

        /// <summary>脱困总时间用完</summary>
        Timeout
    }

    /// <summary>开始脱困的时间</summary>
    private TimeSpan _startTime;

    /// <summary>最近一次识别到的坐标</summary>
    private Point2f _position;

    /// <summary>当前是否在飞行，飞行中不后退也不跳跃，避免收起风之翼</summary>
    private bool _isFlying;

    /// <summary>离目标的当前距离</summary>
    public double Distance => _position.DistanceTo(target);

    /// <summary>执行脱困，并把结果写入卡点记录</summary>
    /// <param name="stuckPosition">卡住的位置</param>
    /// <param name="record">卡点记录</param>
    public async Task<UnstuckResult> RunAsync(Point2f stuckPosition, StuckRecord record)
    {
        _startTime = mover.Elapsed;
        _position = stuckPosition;
        try
        {
            // 1. 先离开攀爬状态。攀爬路径点本来就要爬，不下落
            var sample = Observe();
            var wasClimbing = sample.Motion == MotionStatus.Climb;
            if (wasClimbing && !isClimbWaypoint)
            {
                await DropAsync();
                sample = Observe();
            }

            // 2. 记录卡住时的状态，位置和朝向在整个脱困期间作为绕行的基准
            var origin = _position;
            var stuckDistance = Distance;
            var heading = GetOrientation(_position, target);
            var canJump = !wasClimbing && !sample.IsSwimming && !_isFlying;

            // 3. 逐个尝试，直到有效或总时间用完
            foreach (var maneuver in UnstuckPlanner.Plan(canJump, record))
            {
                var begin = mover.Elapsed;
                var beginDistance = Distance;
                var end = await ExecuteAsync(maneuver, origin, heading, stuckDistance);
                logger.LogDebug("脱困动作 {Name}：{End}，离目标 {Before:F1} → {After:F1}，用时 {Seconds:F1} 秒",
                    maneuver.DisplayName, end, beginDistance, Distance, (mover.Elapsed - begin).TotalSeconds);

                switch (end)
                {
                    case WalkEnd.Arrived:
                        record.Winner = maneuver;
                        return UnstuckResult.Arrived;
                    case WalkEnd.Reached or WalkEnd.ClimbResumed:
                        record.Winner = maneuver;
                        logger.LogInformation("脱困成功：{Name}，用时 {Seconds:F1} 秒",
                            maneuver.DisplayName, (mover.Elapsed - _startTime).TotalSeconds);
                        return UnstuckResult.Success;
                    case WalkEnd.Timeout:
                        record.Winner = null;
                        record.HasFailed = true;
                        return UnstuckResult.Failed;
                }
            }

            record.Winner = null;
            record.HasFailed = true;
            return UnstuckResult.Failed;
        }
        finally
        {
            // 无论成功、失败、取消或异常，都松开按下的键
            mover.SetForward(false);
            mover.SetBackward(false);
        }
    }

    /// <summary>计算从一点看向另一点的朝向，与 Navigation.GetTargetOrientation 的约定一致</summary>
    /// <param name="from">起点</param>
    /// <param name="to">终点</param>
    public static float GetOrientation(Point2f from, Point2f to)
    {
        var angle = Math.Atan2(to.Y - from.Y, to.X - from.X) * 180 / Math.PI;
        return (float)((angle + 360) % 360);
    }

    /// <summary>执行一个动作。返回 Reached 表示已验证有效，返回 Obstructed 或 Completed 表示无效</summary>
    /// <param name="maneuver">动作</param>
    /// <param name="origin">卡住的位置</param>
    /// <param name="heading">卡住时朝向目标的方向</param>
    /// <param name="stuckDistance">卡住时离目标的距离</param>
    private async Task<WalkEnd> ExecuteAsync(UnstuckManeuver maneuver, Point2f origin, float heading, double stuckDistance)
    {
        switch (maneuver.Kind)
        {
            case UnstuckManeuverKind.JumpForward:
                return await ProbeAsync(stuckDistance, UnstuckOptions.JumpForwardSeconds, true);

            case UnstuckManeuverKind.NearDetour:
                return await DetourAsync(origin, heading, maneuver.Side, UnstuckOptions.NearAngle, UnstuckOptions.NearBackSeconds,
                    UnstuckOptions.NearOffset * maneuver.Scale, stuckDistance);

            case UnstuckManeuverKind.FarDetour:
                return await DetourAsync(origin, heading, maneuver.Side, UnstuckOptions.FarAngle, UnstuckOptions.FarBackSeconds,
                    UnstuckOptions.FarOffset * maneuver.Scale, stuckDistance);

            default:
                var end = await RetreatAsync();
                if (IsFinished(end))
                {
                    return end;
                }

                // 位置已经改变，以退到的位置为新的基准
                return await DetourAsync(_position, GetOrientation(_position, target), maneuver.Side, UnstuckOptions.RetreatAngle, 0,
                    UnstuckOptions.RetreatOffset * maneuver.Scale, stuckDistance);
        }
    }

    /// <summary>后退、偏向一侧行走，再朝目标试走</summary>
    /// <param name="origin">基准位置，横向距离从这里算起</param>
    /// <param name="heading">基准朝向</param>
    /// <param name="side">方向，-1 为左，1 为右</param>
    /// <param name="angle">偏转角度</param>
    /// <param name="backSeconds">后退秒数</param>
    /// <param name="offset">需要走到的横向距离</param>
    /// <param name="stuckDistance">卡住时离目标的距离</param>
    private async Task<WalkEnd> DetourAsync(Point2f origin, float heading, int side, float angle, double backSeconds, double offset, double stuckDistance)
    {
        // 1. 转回基准朝向再后退，离开障碍物，给侧向行走留出空间
        if (backSeconds > 0 && !_isFlying)
        {
            await mover.TurnToAsync(heading);
            mover.SetBackward(true);
            await mover.WaitAsync((int)(backSeconds * 1000));
            mover.SetBackward(false);
        }

        // 2. 走到指定的横向距离。按距离而不是时间控制，因为换边时人还停在另一侧
        await mover.TurnToAsync(GetSideOrientation(_position));
        var end = await WalkAsync(GetSideOrientation, UnstuckOptions.SideWalkSeconds, UnstuckOptions.SideBlockedSeconds,
            UnstuckOptions.SideBlockedRange, () => GetOffset(_position) >= offset, false);
        if (IsFinished(end))
        {
            return end;
        }

        // 3. 朝目标试走，验证是否绕过。这一侧走不动时也要试，可能已经绕开了障碍物
        return await ProbeAsync(stuckDistance, UnstuckOptions.ProbeSeconds, false);

        // 朝这一侧的横向距离，负数表示人还在另一侧
        double GetOffset(Point2f position)
        {
            var radians = heading * Math.PI / 180;
            return side * ((position.Y - origin.Y) * Math.Cos(radians) - (position.X - origin.X) * Math.Sin(radians));
        }

        // 还在另一侧时先横着走回来，斜着走会再次撞上同一个障碍物
        float GetSideOrientation(Point2f position) =>
            (heading + side * (GetOffset(position) < 0 ? 90 : angle) + 360) % 360;
    }

    /// <summary>朝目标前进，比卡住时和试走开始时都更靠近目标才算有效</summary>
    /// <param name="stuckDistance">卡住时离目标的距离</param>
    /// <param name="seconds">最长秒数</param>
    /// <param name="jump">是否边走边跳</param>
    private async Task<WalkEnd> ProbeAsync(double stuckDistance, double seconds, bool jump)
    {
        Observe();
        await mover.TurnToAsync(GetOrientation(_position, target));
        // 同时和试走开始时比较：侧向行走可能已经靠近目标，但前方仍然有障碍物
        var required = Math.Min(stuckDistance, Distance) - UnstuckOptions.ProgressDistance;
        return await WalkAsync(p => GetOrientation(p, target), seconds, UnstuckOptions.ProbeBlockedSeconds,
            UnstuckOptions.ProbeBlockedRange, () => Distance <= required, jump);
    }

    /// <summary>沿走过的轨迹逐点退回</summary>
    private async Task<WalkEnd> RetreatAsync()
    {
        var points = trail.GetRetreatPoints(_position);
        var deadline = mover.Elapsed + TimeSpan.FromSeconds(UnstuckOptions.RetreatSeconds);
        foreach (var point in points)
        {
            var remaining = (deadline - mover.Elapsed).TotalSeconds;
            if (remaining <= 0)
            {
                break;
            }

            await mover.TurnToAsync(GetOrientation(_position, point));
            var end = await WalkAsync(p => GetOrientation(p, point), remaining, UnstuckOptions.SideBlockedSeconds,
                UnstuckOptions.SideBlockedRange, () => _position.DistanceTo(point) <= UnstuckOptions.RetreatArriveDistance, false);
            if (IsFinished(end))
            {
                return end;
            }

            if (end != WalkEnd.Reached)
            {
                break;
            }
        }

        return WalkEnd.Completed;
    }

    /// <summary>持续前进，直到满足任一结束条件</summary>
    /// <param name="getOrientation">根据当前坐标给出朝向</param>
    /// <param name="maxSeconds">最长秒数</param>
    /// <param name="blockedSeconds">几乎没动持续多少秒结束</param>
    /// <param name="blockedRange">活动范围小于该值算几乎没动</param>
    /// <param name="isReached">提前结束的条件，只在识别到新坐标时检查</param>
    /// <param name="jump">是否边走边跳</param>
    private async Task<WalkEnd> WalkAsync(Func<Point2f, float> getOrientation, double maxSeconds, double blockedSeconds,
        double blockedRange, Func<bool> isReached, bool jump)
    {
        var begin = mover.Elapsed;
        var window = new PositionWindow(blockedSeconds);
        TimeSpan? climbSince = null;
        // 起步时是否已在水中，已在水中时不把游泳当作走错方向
        bool? startedSwimming = null;
        // 起步后再跳，避免原地起跳
        var nextJump = UnstuckOptions.JumpIntervalSeconds / 2;
        try
        {
            while (true)
            {
                var sample = Observe();
                var seconds = (mover.Elapsed - begin).TotalSeconds;

                // 1. 到达、超时
                if (sample.IsArrived)
                {
                    return WalkEnd.Arrived;
                }

                if ((mover.Elapsed - _startTime).TotalSeconds >= UnstuckOptions.TotalSeconds)
                {
                    return WalkEnd.Timeout;
                }

                // 2. 攀爬：短暂攀爬是在翻过矮台阶，持续攀爬说明前方是墙
                if (sample.Motion == MotionStatus.Climb)
                {
                    if (isClimbWaypoint)
                    {
                        return WalkEnd.ClimbResumed;
                    }

                    climbSince ??= mover.Elapsed;
                    if ((mover.Elapsed - climbSince.Value).TotalSeconds >= UnstuckOptions.ClimbToleranceSeconds)
                    {
                        await DropAsync();
                        return WalkEnd.Obstructed;
                    }
                }
                else
                {
                    climbSince = null;
                }

                // 3. 走进水里说明方向不对
                startedSwimming ??= sample.IsSwimming;
                if (sample.IsSwimming && !startedSwimming.Value)
                {
                    return WalkEnd.Obstructed;
                }

                // 4. 根据新坐标判断是否满足条件、是否走不动
                if (sample.Position is { } position)
                {
                    if (isReached())
                    {
                        return WalkEnd.Reached;
                    }

                    window.Add(seconds, position);
                    if (window.IsBlocked(blockedRange))
                    {
                        return WalkEnd.Obstructed;
                    }
                }

                if (seconds >= maxSeconds)
                {
                    return WalkEnd.Completed;
                }

                // 5. 继续前进
                mover.Steer(getOrientation(_position));
                mover.SetForward(true);
                if (jump && seconds >= nextJump)
                {
                    mover.Jump();
                    nextJump += UnstuckOptions.JumpIntervalSeconds;
                }

                await mover.WaitAsync(UnstuckOptions.TickMs);
            }
        }
        finally
        {
            mover.SetForward(false);
        }
    }

    /// <summary>观察当前状态，识别失败时保留上一次的坐标，不用无效坐标计算方向</summary>
    private UnstuckSample Observe()
    {
        var sample = mover.Observe();
        _position = sample.Position ?? _position;
        _isFlying = sample.Motion == MotionStatus.Fly;
        return sample;
    }

    /// <summary>脱离攀爬并等待落地</summary>
    private async Task DropAsync()
    {
        mover.SetForward(false);
        mover.Drop();
        await mover.WaitAsync(UnstuckOptions.DropMs);
    }

    /// <summary>这段行走是否已经决定了整个动作的结果，后续步骤不必再执行</summary>
    /// <param name="end">行走结束的原因</param>
    private static bool IsFinished(WalkEnd end) => end is WalkEnd.Arrived or WalkEnd.ClimbResumed or WalkEnd.Timeout;
}
