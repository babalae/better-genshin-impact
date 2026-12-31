using System;
using System.Threading;

namespace BetterGenshinImpact.Core.Mask;

/// <summary>
/// 地图点位区域状态的存储。写入时按字段合并，内容不变则不通知
/// </summary>
public sealed class MaskWindowMapState : IMaskWindowMapState, IMaskWindowSnapshotSource<MaskWindowMapSnapshot>
{
    private readonly object _lock = new();
    private MaskWindowMapSnapshot _current = MaskWindowMapSnapshot.Empty;

    /// <summary>
    /// 是否有其他功能需要玩家位置，界面线程写入，调度器线程读取
    /// </summary>
    private volatile bool _isPositionRequested;

    /// <inheritdoc />
    public bool IsPositionRequested
    {
        get => _isPositionRequested;
        set => _isPositionRequested = value;
    }

    public MaskWindowMapSnapshot Current => Volatile.Read(ref _current);

    public event Action? Changed;

    public void Update(bool? isInBigMap = null, MaskMapViewport? bigMapViewport = null, MaskMapViewport? miniMapViewport = null)
    {
        lock (_lock)
        {
            var next = new MaskWindowMapSnapshot(
                isInBigMap ?? _current.IsInBigMap,
                bigMapViewport ?? _current.BigMapViewport,
                miniMapViewport ?? _current.MiniMapViewport);
            if (next == _current)
            {
                return;
            }

            Volatile.Write(ref _current, next);
        }

        Changed?.Invoke();
    }

    public void Reset()
    {
        lock (_lock)
        {
            if (_current == MaskWindowMapSnapshot.Empty)
            {
                return;
            }

            Volatile.Write(ref _current, MaskWindowMapSnapshot.Empty);
        }

        Changed?.Invoke();
    }
}
