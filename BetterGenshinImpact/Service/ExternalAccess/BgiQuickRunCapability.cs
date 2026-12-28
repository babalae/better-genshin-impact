using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Service.ExternalAccess.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess;

/// <summary>
/// 快速运行的对外能力：搜索条目、提交运行、查询进度与停止，只依赖 <see cref="QuickRunService"/>，便于单独测试。
/// </summary>
/// <param name="quickRunService">快速运行业务入口。</param>
public sealed class BgiQuickRunCapability(QuickRunService quickRunService)
{
    /// <summary>
    /// 搜索快速运行条目；也可按分类浏览。
    /// </summary>
    /// <param name="query">搜索文字；为空时按分类浏览。</param>
    /// <param name="category">分类；为空时使用搜索。</param>
    /// <param name="limit">最多返回条数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>搜索结果。</returns>
    public async Task<BgiQuickRunSearchResultDto> SearchAsync(string? query, string? category, int limit,
        CancellationToken cancellationToken)
    {
        await quickRunService.EnsureReadyAsync(cancellationToken).ConfigureAwait(false);
        var index = quickRunService.Index;
        limit = Math.Clamp(limit, 1, 200);

        // 1. 搜索文字优先；否则按分类浏览。搜到角色或武器时，和页面一样带出可以直接运行的素材
        IReadOnlyList<QuickRunSearchResult> results;
        var parsedCategory = TryParseCategory(category);
        if (!string.IsNullOrWhiteSpace(query))
        {
            results = index.Search(query.Trim(), key => quickRunService.Settings.Entries.ContainsKey(key), 200);
        }
        else if (parsedCategory is { } browseCategory)
        {
            results = index.Browse(browseCategory);
        }
        else
        {
            results = [];
        }

        var items = new List<QuickRunItem>();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var result in results)
        {
            IEnumerable<QuickRunItem> materials = result.Item is { } item
                ? [item]
                : result.Character is { } character
                    ? index.GetHighlights(character)
                    : result.Weapon is { } weapon ? index.GetMaterials(weapon) : [];
            foreach (var material in materials)
            {
                if (listed.Add(material.Key)) items.Add(material);
            }

            if (items.Count >= limit) break;
        }

        return new BgiQuickRunSearchResultDto
        {
            Query = string.IsNullOrWhiteSpace(query) ? null : query.Trim(),
            Category = string.IsNullOrWhiteSpace(query) && parsedCategory is not null ? parsedCategory.Value.ToString() : null,
            HasRepository = index.HasRepository,
            Items = items.Take(limit).Select(ToDto).ToArray()
        };
    }

    /// <summary>
    /// 解析分类名称；只接受枚举名称，不接受数字字符串，避免无效分类落到浏览的默认分支返回脚本列表。
    /// </summary>
    /// <param name="category">分类文字。</param>
    /// <returns>分类；无效或为空时为 null。</returns>
    private static QuickRunCategory? TryParseCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category)) return null;
        if (int.TryParse(category, out _)) return null;
        return Enum.TryParse<QuickRunCategory>(category, true, out var parsed) && Enum.IsDefined(parsed) ? parsed : null;
    }

    /// <summary>
    /// 提交一次快速运行；不可用或需要确认而未确认的条目拒绝提交。
    /// </summary>
    /// <param name="request">提交请求，含条目唯一键与临时选择。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>新提交的运行 ID。</returns>
    public async Task<BgiQuickRunStartResultDto> StartAsync(BgiQuickRunStartRequest request, CancellationToken cancellationToken)
    {
        await quickRunService.EnsureReadyAsync(cancellationToken).ConfigureAwait(false);
        var item = quickRunService.Index.Find(request.ItemKey)
                   ?? throw new KeyNotFoundException($"快速运行条目“{request.ItemKey}”不存在，请先搜索确认条目唯一键。");

        // 与快速运行页面一致：只有 Ready 直接运行，NeedsConfirm 需要确认，其余不能从这里提交
        var status = quickRunService.GetStatus(item);
        switch (status.Availability)
        {
            case QuickRunAvailability.Unavailable:
                throw new InvalidOperationException($"条目“{item.Name}”现在不能运行：{status.Text}。");
            case QuickRunAvailability.NeedsRepository:
                throw new InvalidOperationException("还没有可用的脚本仓库，请先在 BetterGI 中同步脚本仓库。");
            case QuickRunAvailability.Open:
                throw new InvalidOperationException($"条目“{item.Name}”是独立任务，请在 BetterGI 的独立任务页打开，不能通过快速运行提交。");
            case QuickRunAvailability.NeedsConfirm when !request.Confirm:
                throw new InvalidOperationException(
                    $"条目“{item.Name}”需要确认：{status.ConfirmText ?? status.Text}确认仍要运行请传 confirm=true。");
        }

        // 确认路线时与页面“忽略刷新，全部再跑”相同；秘境和首领确认后照常进入
        var ignoresCooldown = request.IgnoresCooldown
                              || (request.Confirm && item.IsRoute && status.Availability == QuickRunAvailability.NeedsConfirm);
        var preparation = await quickRunService.PrepareAsync(item,
            new QuickRunOptions(ignoresCooldown, request.SkipsCharacterRoutes), cancellationToken).ConfigureAwait(false);
        if (preparation.Plan is null)
        {
            throw new InvalidOperationException(DescribeTeamGap(preparation));
        }

        var runId = await quickRunService.StartAsync(preparation, cancellationToken).ConfigureAwait(false);
        return new BgiQuickRunStartResultDto
        {
            RunId = runId,
            ItemKey = item.Key,
            Name = item.Name
        };
    }

    /// <summary>
    /// 查询当前未结束的快速运行。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>运行说明，正在执行的在前。</returns>
    public async Task<IReadOnlyList<BgiQuickRunRunDto>> GetActiveRunsAsync(CancellationToken cancellationToken)
    {
        // 查询进度只需要索引就绪，避免高频轮询反复读取设置和路线完成记录
        await quickRunService.EnsureIndexAsync(cancellationToken).ConfigureAwait(false);
        return (await quickRunService.GetActiveRunsAsync(cancellationToken).ConfigureAwait(false)).Select(ToDto).ToArray();
    }

    /// <summary>
    /// 查询一次快速运行的进度或结果。
    /// </summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>运行说明。</returns>
    public async Task<BgiQuickRunRunDto> GetRunAsync(string runId, CancellationToken cancellationToken)
    {
        await quickRunService.EnsureIndexAsync(cancellationToken).ConfigureAwait(false);
        return ToDto(await quickRunService.GetRunAsync(runId, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// 停止或取消一次快速运行。
    /// </summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task StopAsync(string runId, CancellationToken cancellationToken)
    {
        await quickRunService.EnsureIndexAsync(cancellationToken).ConfigureAwait(false);
        await quickRunService.StopAsync(runId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 把条目整理成对外 DTO，附带当前状态、队伍说明与可选路线方案。
    /// </summary>
    private BgiQuickRunItemDto ToDto(QuickRunItem item)
    {
        var status = quickRunService.GetStatus(item);
        return new BgiQuickRunItemDto
        {
            Key = item.Key,
            Kind = item.Kind.ToString(),
            Name = item.Name,
            Source = item.Source,
            Target = item.Target,
            IsSupported = item.IsSupported,
            IsRoute = item.IsRoute,
            IsDomain = item.IsDomain,
            Availability = status.Availability.ToString(),
            StatusText = status.Text,
            ConfirmText = status.ConfirmText,
            Team = quickRunService.DescribeTeam(item),
            RouteOptions = item.Routes.Select(option => new BgiQuickRunRouteOptionDto
            {
                Key = option.Key,
                Name = option.Name,
                RouteCount = option.Routes.Count,
                Count = option.Count
            }).ToArray()
        };
    }

    /// <summary>
    /// 把运行摘要整理成对外 DTO。
    /// </summary>
    private static BgiQuickRunRunDto ToDto(QuickRunRunSummary summary) => new()
    {
        RunId = summary.RunId,
        ItemKey = summary.Item?.Key,
        Name = summary.Name,
        State = summary.State.ToString(),
        Detail = summary.Detail,
        Finished = summary.Finished,
        Total = summary.Total,
        IsActive = summary.IsActive
    };

    /// <summary>
    /// 把运行前检查缺少的队伍说明成外部调用方可读的原因。
    /// </summary>
    private static string DescribeTeamGap(QuickRunPreparation preparation) => preparation.Gap switch
    {
        QuickRunTeamGap.Combat => "还没有选好“打秘境和首领”的战斗队伍，请先在 BetterGI 快速运行页面选好队伍。",
        QuickRunTeamGap.Collect => "还没有选好“采集”队伍，请先在 BetterGI 快速运行页面选好队伍。",
        QuickRunTeamGap.Characters => $"有 {preparation.AffectedRoutes}/{preparation.TotalRoutes} 条路线需要特定角色（{preparation.MissingCharacters.DescribeCharacters()}），"
            + "请先在 BetterGI 快速运行页面为这些角色选好队伍，或改传 skipsCharacterRoutes。",
        _ => "还没有选好队伍，不能运行。"
    };
}
