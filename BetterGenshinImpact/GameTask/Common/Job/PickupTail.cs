using System;

namespace BetterGenshinImpact.GameTask.Common.Job;

/// <summary>在扫描截止时处理仍可见的拾取提示或光柱，不开启新一轮搜索。</summary>
internal sealed class PickupTail
{
    /// <summary>追加处理时间固定，防止持续的非掉落交互提示阻塞路线。</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>截止时是否已进入收尾。</summary>
    public bool Active { get; private set; }

    /// <summary>允许一帧漏检，避免刚拾取的物品消失后下一项还没有显示。</summary>
    private bool _emptyFrame;

    /// <summary>仅从正常扫描时间耗尽后调用，返回是否仍应处理当前视野。</summary>
    public bool Continue(TimeSpan overtime, bool hasItems, bool prompt)
    {
        if (overtime >= Limit) return false;
        if (hasItems || prompt)
        {
            Active = true;
            _emptyFrame = false;
            return true;
        }

        if (!Active || _emptyFrame) return false;
        _emptyFrame = true;
        return true;
    }
}
