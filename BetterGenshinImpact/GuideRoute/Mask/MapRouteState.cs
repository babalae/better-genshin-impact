using System;
using System.Threading;
using BetterGenshinImpact.Core.Mask;

namespace BetterGenshinImpact.GuideRoute.Mask;

/// <summary>
/// 路线的遮罩状态：<see cref="GuideRouteService"/> 写入，遮罩窗口读取后重绘
/// </summary>
public sealed class MapRouteState : IMaskWindowSnapshotSource<MapRouteScene>
{
    /// <summary>当前快照</summary>
    private MapRouteScene _current = MapRouteScene.Empty;

    /// <inheritdoc />
    public MapRouteScene Current => Volatile.Read(ref _current);

    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>
    /// 写入新的路线，内容不变时不通知
    /// </summary>
    public void Publish(MapRouteScene scene)
    {
        if (scene == Current)
        {
            return;
        }

        Volatile.Write(ref _current, scene);
        Changed?.Invoke();
    }
}
