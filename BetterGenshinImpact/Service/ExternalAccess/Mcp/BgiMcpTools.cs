using BetterGenshinImpact.Service.ExternalAccess.Models;
using ModelContextProtocol.Server;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Mcp;

/// <summary>
/// 将共享 BetterGI 外部访问能力适配为 MCP 工具。
/// </summary>
[McpServerToolType]
public sealed class BgiMcpTools
{
    /// <summary>
    /// 与传输协议无关的共享能力服务。
    /// </summary>
    private readonly IBgiExternalCapabilityService _capabilityService;

    /// <summary>
    /// 创建 BetterGI MCP 工具适配器。
    /// </summary>
    /// <param name="capabilityService">共享能力服务。</param>
    public BgiMcpTools(IBgiExternalCapabilityService capabilityService)
    {
        _capabilityService = capabilityService;
    }

    /// <summary>
    /// 获取当前 BetterGI 主实例健康状态。
    /// </summary>
    /// <param name="cancellationToken">MCP 请求取消令牌。</param>
    /// <returns>共享健康状态 DTO。</returns>
    [McpServerTool(Name = "get_bgi_health", UseStructuredContent = true)]
    [Description("获取当前 BetterGI 主实例的健康状态、进程信息与运行时长。")]
    public Task<BgiHealthDto> GetHealthAsync(CancellationToken cancellationToken)
    {
        return _capabilityService.GetHealthAsync(cancellationToken);
    }

    /// <summary>
    /// 获取 BetterGI 与外部访问 API 版本。
    /// </summary>
    /// <param name="cancellationToken">MCP 请求取消令牌。</param>
    /// <returns>共享版本 DTO。</returns>
    [McpServerTool(Name = "get_bgi_version", UseStructuredContent = true)]
    [Description("获取 BetterGI 产品版本和外部访问 API 版本。")]
    public Task<BgiVersionDto> GetVersionAsync(CancellationToken cancellationToken)
    {
        return _capabilityService.GetVersionAsync(cancellationToken);
    }

    /// <summary>
    /// 搜索快速运行条目，或按分类浏览。
    /// </summary>
    /// <param name="query">搜索文字，例如材料、角色或首领名称；为空时按分类浏览。</param>
    /// <param name="category">分类：Characters、Weapons、Domains、Artifacts、Bosses、Specialties、Monsters、MineralsAndFood、Scripts。</param>
    /// <param name="limit">最多返回条数，默认 20。</param>
    /// <param name="cancellationToken">MCP 请求取消令牌。</param>
    /// <returns>可运行的条目及其当前状态。</returns>
    [McpServerTool(Name = "search_quick_run_items", UseStructuredContent = true)]
    [Description("搜索或浏览 BetterGI“快速运行”中可以直接运行的条目（秘境、首领、采集路线、脚本等），返回每个条目的唯一键、当前能否运行、状态说明、队伍说明与路线方案。启动运行前先用它确认 itemKey。")]
    public Task<BgiQuickRunSearchResultDto> SearchQuickRunItemsAsync(
        [Description("搜索文字，例如材料、角色或首领名称；为空时按分类浏览")] string? query,
        [Description("分类：Characters、Weapons、Domains、Artifacts、Bosses、Specialties、Monsters、MineralsAndFood、Scripts")] string? category,
        [Description("最多返回条数，默认 20")] int? limit,
        CancellationToken cancellationToken)
    {
        return _capabilityService.SearchQuickRunItemsAsync(query, category, limit ?? 20, cancellationToken);
    }

    /// <summary>
    /// 提交一次快速运行。
    /// </summary>
    /// <param name="itemKey">条目唯一键。</param>
    /// <param name="ignoresCooldown">没刷新的路线是否也跑，默认 false。</param>
    /// <param name="skipsCharacterRoutes">是否跳过需要特定角色的路线，默认 false。</param>
    /// <param name="confirm">条目状态为 NeedsConfirm 时是否仍要运行，默认 false。</param>
    /// <param name="cancellationToken">MCP 请求取消令牌。</param>
    /// <returns>新提交的运行 ID。</returns>
    [McpServerTool(Name = "start_quick_run", UseStructuredContent = true)]
    [Description("提交一次 BetterGI“快速运行”，例如自动秘境、首领讨伐、采集路线或脚本。itemKey 必须来自 search_quick_run_items 的结果。提交后返回 runId，需用 get_quick_run 查询进度。若缺少队伍选择会返回错误说明，需要先在 BetterGI 快速运行页面选好队伍。")]
    public Task<BgiQuickRunStartResultDto> StartQuickRunAsync(
        [Description("条目唯一键，来自 search_quick_run_items 的结果")] string itemKey,
        [Description("没刷新的路线是否也跑，默认 false；仅在条目确认需要时使用")] bool? ignoresCooldown,
        [Description("是否跳过需要特定角色的路线，默认 false")] bool? skipsCharacterRoutes,
        [Description("条目状态为 NeedsConfirm 时是否仍要运行，默认 false；确认路线等同页面的“忽略刷新，全部再跑”")] bool? confirm,
        CancellationToken cancellationToken)
    {
        return _capabilityService.StartQuickRunAsync(new BgiQuickRunStartRequest
        {
            ItemKey = itemKey,
            IgnoresCooldown = ignoresCooldown ?? false,
            SkipsCharacterRoutes = skipsCharacterRoutes ?? false,
            Confirm = confirm ?? false
        }, cancellationToken);
    }

    /// <summary>
    /// 查询当前未结束的快速运行。
    /// </summary>
    /// <param name="cancellationToken">MCP 请求取消令牌。</param>
    /// <returns>正在执行和排队中的运行。</returns>
    [McpServerTool(Name = "get_active_quick_runs", UseStructuredContent = true)]
    [Description("查询 BetterGI“快速运行”中尚未结束的运行，返回正在执行和排队中的运行 ID、状态与进度说明。")]
    public Task<IReadOnlyList<BgiQuickRunRunDto>> GetActiveQuickRunsAsync(CancellationToken cancellationToken)
    {
        return _capabilityService.GetActiveQuickRunsAsync(cancellationToken);
    }

    /// <summary>
    /// 查询一次快速运行的进度或结果。
    /// </summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="cancellationToken">MCP 请求取消令牌。</param>
    /// <returns>运行状态与结果说明。</returns>
    [McpServerTool(Name = "get_quick_run", UseStructuredContent = true)]
    [Description("查询一次“快速运行”的进度或结果，返回状态（Queued、Running、Completed、TeamProblem、Failed、Stopped 等）、已结束与总条数、进度或失败原因。")]
    public Task<BgiQuickRunRunDto> GetQuickRunAsync(
        [Description("运行 ID，由 start_quick_run 返回")] string runId,
        CancellationToken cancellationToken)
    {
        return _capabilityService.GetQuickRunAsync(runId, cancellationToken);
    }

    /// <summary>
    /// 停止或取消一次快速运行。
    /// </summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="cancellationToken">MCP 请求取消令牌。</param>
    /// <returns>包含已请求停止运行 ID 的结果。</returns>
    [McpServerTool(Name = "stop_quick_run", UseStructuredContent = true)]
    [Description("停止或取消一次“快速运行”；排队中的立即取消，执行中的发出取消请求，由执行器随后退出。")]
    public async Task<BgiQuickRunStopResultDto> StopQuickRunAsync(
        [Description("运行 ID，由 start_quick_run 返回")] string runId,
        CancellationToken cancellationToken)
    {
        await _capabilityService.StopQuickRunAsync(runId, cancellationToken);
        return new BgiQuickRunStopResultDto { RunId = runId };
    }
}
