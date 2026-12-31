namespace BetterGenshinImpact.Core.Mask;

/// <summary>
/// 遮罩窗口地图点位区域的状态入口（业务侧）。线程安全，立即返回
/// </summary>
public interface IMaskWindowMapState
{
    /// <summary>
    /// 地图遮罩以外的功能（例如视频跟跑）是否需要玩家位置。为 true 时即使地图遮罩未开启，也会识别大、小地图
    /// </summary>
    bool IsPositionRequested { get; set; }

    /// <summary>
    /// 字段为 null 表示不修改；多次调用合并为一个快照
    /// </summary>
    void Update(bool? isInBigMap = null, MaskMapViewport? bigMapViewport = null, MaskMapViewport? miniMapViewport = null);

    /// <summary>
    /// 退出大地图并清空两个视口。在任务开始、地图遮罩关闭时调用
    /// </summary>
    void Reset();
}

/// <summary>
/// 地图点位区域的不可变快照
/// </summary>
/// <param name="IsInBigMap">是否在大地图界面</param>
/// <param name="BigMapViewport">大地图视口</param>
/// <param name="MiniMapViewport">小地图视口</param>
public sealed record MaskWindowMapSnapshot(bool IsInBigMap, MaskMapViewport BigMapViewport, MaskMapViewport MiniMapViewport)
{
    /// <summary>
    /// 当前界面使用的视口：大地图界面为大地图视口，否则为小地图视口
    /// </summary>
    public MaskMapViewport ActiveViewport => IsInBigMap ? BigMapViewport : MiniMapViewport;

    public static MaskWindowMapSnapshot Empty { get; } = new(false, default, default);
}
