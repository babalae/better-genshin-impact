using System;
using System.Collections.Generic;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>最近的快速运行对应的条目和快照。只保留最近的一些，软件长时间开着也不会一直增加；没有保留的可以从运行记录重新读取。</summary>
internal sealed class QuickRunRecentRuns
{
    /// <summary>保留多少次运行，远多于同时在排队和显示的数量。</summary>
    private const int Capacity = 64;

    /// <summary>保护下面两个集合；接口和页面在不同线程使用。</summary>
    private readonly object _gate = new();

    /// <summary>保留的运行，以运行 ID 索引。</summary>
    private readonly Dictionary<string, RecentRun> _runs = new(StringComparer.Ordinal);

    /// <summary>运行 ID，先加入的在前。</summary>
    private readonly Queue<string> _order = new();

    /// <summary>取得一次运行的记录，没有时建立，超出数量时去掉最早的。</summary>
    /// <param name="runId">运行 ID。</param>
    /// <returns>可以直接补充内容的记录。</returns>
    public RecentRun Get(string runId)
    {
        lock (_gate)
        {
            if (_runs.TryGetValue(runId, out var run)) return run;
            if (_order.Count == Capacity) _runs.Remove(_order.Dequeue());
            _order.Enqueue(runId);
            return _runs[runId] = new RecentRun();
        }
    }

    /// <summary>一次运行的记录。</summary>
    public sealed class RecentRun
    {
        /// <summary>提交时的条目，还没有快照时用它说明在运行什么；不是本次启动后提交的为 null。</summary>
        public QuickRunItem? Item { get; set; }

        /// <summary>已经解析的快照；运行还没有开始时为 null。</summary>
        public PuloniaTaskSnapshot? Snapshot { get; set; }
    }
}
