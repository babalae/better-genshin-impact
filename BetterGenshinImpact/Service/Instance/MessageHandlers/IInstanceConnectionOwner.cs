using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Instance.MessageHandlers;

/// <summary>
/// 一条命名管道连接的持有者：主程序端为 <see cref="BackgroundProcessHub"/>，后台进程端为 <see cref="RootProcessClient"/>。
/// </summary>
internal interface IInstanceConnectionOwner
{
    /// <summary>
    /// 是否转发相对鼠标。
    /// </summary>
    bool IsGameMouseModeEnabled { get; }

    /// <summary>
    /// 处理一条请求。
    /// </summary>
    /// <param name="connection">收到请求的连接</param>
    /// <param name="request">请求</param>
    /// <param name="cancellationToken">连接关闭时取消</param>
    /// <returns>响应</returns>
    Task<InstanceIpcEnvelope> HandleRequestAsync(InstanceConnection connection, InstanceIpcEnvelope request,
        CancellationToken cancellationToken);

    /// <summary>
    /// 已接受退出请求并写回响应，开始结束本进程，不等待完成。
    /// </summary>
    void OnExitAccepted();

    /// <summary>
    /// 在桌面分身中执行一批相对鼠标移动。
    /// </summary>
    /// <returns>是否已由游戏接收</returns>
    bool ReceiveRelativeMouseBatch(InstanceConnection connection, ulong firstSequence, IReadOnlyList<RelativeMouseSample> samples);

    /// <summary>
    /// 主程序收到一批相对鼠标移动的执行结果。
    /// </summary>
    void ReceiveRelativeMouseResult(InstanceConnection connection, RelativeMouseResult result);

    /// <summary>
    /// 连接已经关闭。
    /// </summary>
    void ConnectionClosed(InstanceConnection connection);
}
