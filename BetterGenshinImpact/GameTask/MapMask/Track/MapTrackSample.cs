using System;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;

namespace BetterGenshinImpact.GameTask.MapMask.Track;

/// <summary>
/// 角色的动作
/// </summary>
public enum MapTrackMotion
{
    /// <summary>普通状态：站立、行走、奔跑，以及还不能识别的动作</summary>
    Normal,

    /// <summary>跳跃，根据跳跃键推断</summary>
    Jump,

    /// <summary>攀爬</summary>
    Climb,

    /// <summary>飞行</summary>
    Fly,
}

/// <summary>
/// 一次成功的小地图定位
/// </summary>
/// <param name="Time">截图时间，取自 <see cref="MapTrackRecorder.Now"/></param>
/// <param name="MapType">所在地图</param>
/// <param name="X">游戏坐标 X</param>
/// <param name="Y">游戏坐标 Y</param>
/// <param name="Motion">同一帧画面中识别到的动作，不会是 <see cref="MapTrackMotion.Jump"/></param>
/// <param name="Layer">命中的地下分层，在地表时为 null</param>
public readonly record struct MapTrackSample(TimeSpan Time, MapTypes MapType, double X, double Y, MapTrackMotion Motion, string? Layer = null);
