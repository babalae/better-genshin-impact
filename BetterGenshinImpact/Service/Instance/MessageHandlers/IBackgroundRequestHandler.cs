using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Instance.MessageHandlers;

/// <summary>
/// 后台进程处理主程序发来的请求。
/// </summary>
internal interface IBackgroundRequestHandler
{
    /// <summary>
    /// 执行一个操作。
    /// </summary>
    /// <param name="request">操作与参数</param>
    /// <param name="ct">连接关闭时取消</param>
    /// <returns>操作的结果</returns>
    Task<InvokeResponse> InvokeAsync(InvokeRequest request, CancellationToken ct);

    /// <summary>
    /// 显示或收起游戏画面窗口。
    /// </summary>
    /// <param name="isVisible">是否显示</param>
    Task SetWindowVisibleAsync(bool isVisible);

    /// <summary>
    /// 软件设置或账号设置已由主程序更新。
    /// </summary>
    void OnSettingsChanged();

    /// <summary>
    /// 退出网页版云原神，然后结束本进程。
    /// </summary>
    Task ExitAsync();
}
