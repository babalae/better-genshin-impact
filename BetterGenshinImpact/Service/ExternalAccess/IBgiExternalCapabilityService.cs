using BetterGenshinImpact.Service.ExternalAccess.Models;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess;

/// <summary>
/// 与 HTTP、MCP 等传输协议无关的 BetterGI 外部访问能力。
/// </summary>
public interface IBgiExternalCapabilityService
{
    /// <summary>
    /// 获取当前 BetterGI 主实例的健康状态。
    /// </summary>
    /// <param name="cancellationToken">取消操作的令牌。</param>
    /// <returns>健康状态。</returns>
    Task<BgiHealthDto> GetHealthAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 获取 BetterGI 与外部访问 API 的版本信息。
    /// </summary>
    /// <param name="cancellationToken">取消操作的令牌。</param>
    /// <returns>版本信息。</returns>
    Task<BgiVersionDto> GetVersionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 搜索快速运行条目；也可按分类浏览。
    /// </summary>
    /// <param name="query">搜索文字；为空时按分类浏览。</param>
    /// <param name="category">分类；为空时使用搜索。</param>
    /// <param name="limit">最多返回条数。</param>
    /// <param name="cancellationToken">取消操作的令牌。</param>
    /// <returns>搜索结果。</returns>
    Task<BgiQuickRunSearchResultDto> SearchQuickRunItemsAsync(string? query, string? category, int limit,
        CancellationToken cancellationToken);

    /// <summary>
    /// 提交一次快速运行。
    /// </summary>
    /// <param name="request">提交请求，含条目唯一键与临时选择。</param>
    /// <param name="cancellationToken">取消操作的令牌。</param>
    /// <returns>新提交的运行 ID。</returns>
    Task<BgiQuickRunStartResultDto> StartQuickRunAsync(BgiQuickRunStartRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// 等待一次快速运行进入最终状态；超时或取消时返回当前状态。
    /// </summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="timeoutSeconds">最长等待秒数。</param>
    /// <param name="cancellationToken">取消操作的令牌。</param>
    /// <returns>运行说明。</returns>
    Task<BgiQuickRunRunDto> WaitForQuickRunAsync(string runId, int timeoutSeconds, CancellationToken cancellationToken);

    /// <summary>
    /// 查询快速运行各用途当前的队伍选择与可选队伍。
    /// </summary>
    /// <param name="cancellationToken">取消操作的令牌。</param>
    /// <returns>队伍选择与可选队伍。</returns>
    Task<BgiQuickRunTeamsDto> GetQuickRunTeamsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 修改快速运行某一用途的队伍选择。
    /// </summary>
    /// <param name="request">修改请求，指定用途与新的选择。</param>
    /// <param name="cancellationToken">取消操作的令牌。</param>
    /// <returns>修改后的队伍选择与可选队伍。</returns>
    Task<BgiQuickRunTeamsDto> UpdateQuickRunTeamAsync(BgiQuickRunTeamUpdateRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// 查询当前未结束的快速运行。
    /// </summary>
    /// <param name="cancellationToken">取消操作的令牌。</param>
    /// <returns>运行说明，正在执行的在前。</returns>
    Task<IReadOnlyList<BgiQuickRunRunDto>> GetActiveQuickRunsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 查询最近的快速运行，包括已经结束的。
    /// </summary>
    /// <param name="limit">最多返回条数。</param>
    /// <param name="cancellationToken">取消操作的令牌。</param>
    /// <returns>运行说明，按提交时间从新到旧排列。</returns>
    Task<IReadOnlyList<BgiQuickRunRunDto>> ListQuickRunRunsAsync(int limit, CancellationToken cancellationToken);

    /// <summary>
    /// 查询一次快速运行的进度或结果。
    /// </summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="cancellationToken">取消操作的令牌。</param>
    /// <returns>运行说明。</returns>
    Task<BgiQuickRunRunDto> GetQuickRunAsync(string runId, CancellationToken cancellationToken);

    /// <summary>
    /// 停止或取消一次快速运行。
    /// </summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="cancellationToken">取消操作的令牌。</param>
    Task StopQuickRunAsync(string runId, CancellationToken cancellationToken);
}
