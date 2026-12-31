using System;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.MapMask;

/// <summary>跨截图会话跟踪地图定位与神瞳 OCR，保证卸载推理运行库前所有在途工作已返回。</summary>
internal sealed class MapInferenceWorkers
{
    /// <summary>触发器可能先于后台计算退役，登记范围与进程中的 GPU 实例一致。</summary>
    internal static MapInferenceWorkers Shared { get; } = new();

    /// <summary>投递和关闭共用同一把锁，避免关停漏掉尚未起跑的任务。</summary>
    private readonly object _gate = new();

    /// <summary>已排队或正在运行的工作数。</summary>
    private int _active;

    /// <summary>停止后拒绝新任务，包括仍在计算的小地图派生的 OCR。</summary>
    private volatile bool _stopping;

    /// <summary>退出时使无需等待的网络请求失效。</summary>
    internal bool IsStopping => _stopping;

    /// <summary>登记成功后由后台任务接管资源，关停期间由调用方自行释放。</summary>
    internal bool TryRun(Action work)
    {
        lock (_gate)
        {
            if (_stopping) return false;

            _ = Task.Run(() =>
            {
                try
                {
                    work();
                }
                finally
                {
                    lock (_gate)
                    {
                        if (--_active == 0) Monitor.PulseAll(_gate);
                    }
                }
            });
            _active++;
            return true;
        }
    }

    /// <summary>同步排空，可由应用退出和进程退出兜底重复调用。</summary>
    internal void StopAndWait()
    {
        lock (_gate)
        {
            _stopping = true;
            while (_active != 0) Monitor.Wait(_gate);
        }
    }
}
