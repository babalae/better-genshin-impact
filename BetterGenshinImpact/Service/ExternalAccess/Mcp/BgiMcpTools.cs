using BetterGenshinImpact.Service.ExternalAccess.Models;
using ModelContextProtocol.Server;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json;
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
    /// <param name="routeOption">临时使用的路线方案 Key，来自搜索结果的 routeOptions；只对本次运行生效，不保存。</param>
    /// <param name="teamMode">临时队伍来源：Team、Current 或 Condition；只对本次运行生效，不保存。</param>
    /// <param name="teamId">临时使用的战斗队伍 ID，来自 get_quick_run_teams；teamMode 为 Team 时使用。</param>
    /// <param name="parameters">临时覆盖的参数 JSON 对象，与已保存的参数同结构；只对本次运行生效，不保存。</param>
    /// <param name="cancellationToken">MCP 请求取消令牌。</param>
    /// <returns>新提交的运行 ID。</returns>
    [McpServerTool(Name = "start_quick_run", UseStructuredContent = true)]
    [Description("提交一次 BetterGI“快速运行”，例如自动秘境、首领讨伐、采集路线或脚本。itemKey 必须来自 search_quick_run_items 的结果。提交后返回 runId，需用 get_quick_run 查询进度。若缺少队伍选择会返回错误说明，需要先在 BetterGI 快速运行页面选好队伍。可用 routeOption、teamMode/teamId、parameters 临时指定路线方案、队伍或参数，只对本次运行生效，不修改已保存的设置。")]
    public Task<BgiQuickRunStartResultDto> StartQuickRunAsync(
        [Description("条目唯一键，来自 search_quick_run_items 的结果")] string itemKey,
        [Description("没刷新的路线是否也跑，默认 false；仅在条目确认需要时使用")] bool? ignoresCooldown,
        [Description("是否跳过需要特定角色的路线，默认 false")] bool? skipsCharacterRoutes,
        [Description("条目状态为 NeedsConfirm 时是否仍要运行，默认 false；确认路线等同页面的“忽略刷新，全部再跑”")] bool? confirm,
        [Description("临时使用的路线方案 Key，来自 search_quick_run_items 结果的 routeOptions；只对本次运行生效，不保存")] string? routeOption,
        [Description("临时队伍来源：Team（使用 teamId 指定的战斗队伍）、Current（用当前队伍不切换）或 Condition（按地图追踪条件配置，仅路线）；只对本次运行生效，不保存")] string? teamMode,
        [Description("临时使用的战斗队伍 ID，来自 get_quick_run_teams；teamMode 为 Team 时使用，省略时使用默认战斗队伍")] string? teamId,
        [Description("临时覆盖的参数 JSON 对象，与已保存的参数同结构：秘境和首领为任务参数，脚本为脚本设置；只对本次运行生效，不保存")] JsonElement? parameters,
        CancellationToken cancellationToken)
    {
        var team = string.IsNullOrWhiteSpace(teamMode) && string.IsNullOrWhiteSpace(teamId)
            ? null
            : new BgiQuickRunTeamChoiceDto { Mode = teamMode, TeamId = teamId };
        return _capabilityService.StartQuickRunAsync(new BgiQuickRunStartRequest
        {
            ItemKey = itemKey,
            IgnoresCooldown = ignoresCooldown ?? false,
            SkipsCharacterRoutes = skipsCharacterRoutes ?? false,
            Confirm = confirm ?? false,
            RouteOption = routeOption,
            Team = team,
            Parameters = parameters
        }, cancellationToken);
    }

    /// <summary>
    /// 查询快速运行各用途当前的队伍选择与可选队伍。
    /// </summary>
    /// <param name="cancellationToken">MCP 请求取消令牌。</param>
    /// <returns>队伍选择与可选队伍。</returns>
    [McpServerTool(Name = "get_quick_run_teams", UseStructuredContent = true)]
    [Description("查询 BetterGI“快速运行”各用途当前的队伍选择（打秘境和首领、打怪路线、采集、特定角色）以及可选的战斗队伍。启动运行前可用它确认是否缺少队伍选择。")]
    public Task<BgiQuickRunTeamsDto> GetQuickRunTeamsAsync(CancellationToken cancellationToken)
    {
        return _capabilityService.GetQuickRunTeamsAsync(cancellationToken);
    }

    /// <summary>
    /// 修改快速运行某一用途的队伍选择。
    /// </summary>
    /// <param name="purpose">用途：Combat、RouteCombat、Collect 或 Characters。</param>
    /// <param name="character">特定角色要求，例如 Nahida；purpose 为 Characters 时必填。</param>
    /// <param name="mode">队伍来源：Team、Current 或 Condition；留空表示清除选择。</param>
    /// <param name="teamId">战斗队伍 ID，mode 为 Team 时使用；Combat 留空时使用默认战斗队伍。</param>
    /// <param name="partyName">游戏内队伍名；填写时自动登记为战斗队伍并使用它，不能与 mode、teamId 混用。</param>
    /// <param name="cancellationToken">MCP 请求取消令牌。</param>
    /// <returns>修改后的队伍选择与可选队伍。</returns>
    [McpServerTool(Name = "update_quick_run_team", UseStructuredContent = true)]
    [Description("修改 BetterGI“快速运行”某一用途的队伍选择。可用 get_quick_run_teams 查看当前选择和可选队伍；start_quick_run 因缺少队伍失败时用它设置。")]
    public Task<BgiQuickRunTeamsDto> UpdateQuickRunTeamAsync(
        [Description("用途：Combat（打秘境和首领）、RouteCombat（打怪路线）、Collect（采集）、Characters（需要特定角色的路线）")] string purpose,
        [Description("特定角色要求，例如 Nahida、Mining、Hydro；purpose 为 Characters 时必填")] string? character,
        [Description("队伍来源：Team（使用 teamId 指定的战斗队伍）、Current（用当前队伍不切换）、Condition（按地图追踪条件配置，仅路线用途）；留空表示清除选择")] string? mode,
        [Description("战斗队伍 ID，来自 get_quick_run_teams；mode 为 Team 时使用，Combat 留空时使用默认战斗队伍")] string? teamId,
        [Description("游戏内队伍名；填写时自动登记为战斗队伍并使用它，不能与 mode、teamId 混用")] string? partyName,
        CancellationToken cancellationToken)
    {
        return _capabilityService.UpdateQuickRunTeamAsync(new BgiQuickRunTeamUpdateRequest
        {
            Purpose = purpose,
            Character = character,
            Mode = mode,
            TeamId = teamId,
            PartyName = partyName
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
    /// 查询最近的快速运行，包括已经结束的。
    /// </summary>
    /// <param name="limit">最多返回条数，默认 20。</param>
    /// <param name="cancellationToken">MCP 请求取消令牌。</param>
    /// <returns>最近的快速运行。</returns>
    [McpServerTool(Name = "list_quick_run_runs", UseStructuredContent = true)]
    [Description("查询 BetterGI“快速运行”最近的运行记录，包括已经结束的，按提交时间从新到旧排列，返回运行 ID、状态、进度或结果说明。")]
    public Task<IReadOnlyList<BgiQuickRunRunDto>> ListQuickRunRunsAsync(
        [Description("最多返回条数，默认 20")] int? limit,
        CancellationToken cancellationToken)
    {
        return _capabilityService.ListQuickRunRunsAsync(limit ?? 20, cancellationToken);
    }

    /// <summary>
    /// 查询一次快速运行的进度或结果；可等待运行结束。
    /// </summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="wait">是否等待运行结束再返回，默认 false。</param>
    /// <param name="timeoutSeconds">等待时的最长等待秒数，默认 30。</param>
    /// <param name="cancellationToken">MCP 请求取消令牌。</param>
    /// <returns>运行状态与结果说明。</returns>
    [McpServerTool(Name = "get_quick_run", UseStructuredContent = true)]
    [Description("查询一次“快速运行”的进度或结果，返回状态（Queued、Running、Completed、TeamProblem、Failed、Stopped 等）、已结束与总条数、进度或失败原因。wait=true 时等待运行结束或超时再返回。")]
    public async Task<BgiQuickRunRunDto> GetQuickRunAsync(
        [Description("运行 ID，由 start_quick_run 返回")] string runId,
        [Description("是否等待运行结束再返回，默认 false")] bool? wait,
        [Description("wait 为 true 时的最长等待秒数，默认 30，范围 1～300")] int? timeoutSeconds,
        CancellationToken cancellationToken)
    {
        return wait == true
            ? await _capabilityService.WaitForQuickRunAsync(runId, timeoutSeconds ?? 30, cancellationToken).ConfigureAwait(false)
            : await _capabilityService.GetQuickRunAsync(runId, cancellationToken).ConfigureAwait(false);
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
