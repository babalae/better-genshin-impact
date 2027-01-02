using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>在账号的游戏所在的地方执行操作：本机直接执行，桌面分身和网页版云原神转给它们的后台进程。</summary>
public interface IAccountOperationHost
{
    /// <summary>账号的游戏是否打开，包括正在打开。</summary>
    /// <param name="accountId">账号 ID。</param>
    bool IsOpen(string accountId);

    /// <summary>
    /// 准备开始一个任务：没有打开时先打开，等到能够操作后返回。本机的任务自己会在开始时打开游戏，这里只检查冲突。
    /// </summary>
    /// <param name="accountId">账号 ID。</param>
    /// <param name="ct">取消打开。</param>
    Task PrepareToStartAsync(string accountId, CancellationToken ct);

    /// <summary>执行操作。</summary>
    /// <param name="accountId">账号 ID。</param>
    /// <param name="operation">操作。</param>
    /// <param name="arguments">参数对象。</param>
    /// <param name="ct">取消等待；已经开始的操作不会因此停止。</param>
    /// <returns>响应对象；操作没有返回数据时为 null。</returns>
    /// <exception cref="ExternalAccessException">操作失败。</exception>
    Task<object?> InvokeAsync(string accountId, ExternalOperation operation, JsonObject arguments, CancellationToken ct);
}
