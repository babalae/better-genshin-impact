using System;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoPathing.Unstuck;

/// <summary>
/// 脱困期间的一次观察
/// </summary>
/// <param name="Position">当前坐标，识别失败时为 null</param>
/// <param name="Motion">运动状态</param>
/// <param name="IsSwimming">是否在游泳</param>
/// <param name="IsArrived">是否已满足路径点的到达条件</param>
public readonly record struct UnstuckSample(Point2f? Position, MotionStatus Motion, bool IsSwimming, bool IsArrived);

/// <summary>
/// 脱困所需的游戏操作。单独成为接口，是为了在不启动游戏的情况下用模拟场景测试完整流程
/// </summary>
public interface IUnstuckMover
{
    /// <summary>累计经过的时间，不含暂停时长</summary>
    TimeSpan Elapsed { get; }

    /// <summary>观察当前状态</summary>
    UnstuckSample Observe();

    /// <summary>站定后转到指定朝向</summary>
    /// <param name="orientation">朝向，单位度，与 Navigation.GetTargetOrientation 一致</param>
    Task TurnToAsync(float orientation);

    /// <summary>行走途中按最近一次观察微调朝向</summary>
    /// <param name="orientation">朝向，单位度</param>
    void Steer(float orientation);

    /// <summary>按下或松开前进键</summary>
    void SetForward(bool pressed);

    /// <summary>按下或松开后退键</summary>
    void SetBackward(bool pressed);

    /// <summary>跳跃</summary>
    void Jump();

    /// <summary>脱离攀爬</summary>
    void Drop();

    /// <summary>等待</summary>
    /// <param name="milliseconds">毫秒数</param>
    Task WaitAsync(int milliseconds);
}
