using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Service.ExternalAccess.Models;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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
                   ?? throw new BgiExternalException(BgiExternalErrorCodes.ItemNotFound,
                       $"快速运行条目“{request.ItemKey}”不存在，请先搜索确认条目唯一键。");

        // 临时选择只影响这一次运行：路线方案、临时队伍与临时参数都不写回已保存的设置
        var routeOption = string.IsNullOrWhiteSpace(request.RouteOption) ? null : request.RouteOption.Trim();
        var team = ParseTemporaryTeam(request.Team);
        var parameters = ParseTemporaryParameters(request.Parameters);

        // 与快速运行页面一致：只有 Ready 直接运行，NeedsConfirm 需要确认，其余不能从这里提交；状态按临时路线方案计算
        QuickRunStatus status;
        try
        {
            status = quickRunService.GetStatus(item, new QuickRunOptions(false, request.SkipsCharacterRoutes, routeOption, team, parameters));
        }
        catch (InvalidOperationException ex)
        {
            // 临时路线方案、队伍或参数不合法属于请求错误
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, ex.Message, ex);
        }
        switch (status.Availability)
        {
            case QuickRunAvailability.Unavailable:
                throw new BgiExternalException(BgiExternalErrorCodes.QuickRunUnavailable,
                    $"条目“{item.Name}”现在不能运行：{status.Text}。");
            case QuickRunAvailability.NeedsRepository:
                throw new BgiExternalException(BgiExternalErrorCodes.RepositoryMissing,
                    "还没有可用的脚本仓库，请先在 BetterGI 中同步脚本仓库。");
            case QuickRunAvailability.Open:
                throw new BgiExternalException(BgiExternalErrorCodes.QuickRunUnavailable,
                    $"条目“{item.Name}”是独立任务，请在 BetterGI 的独立任务页打开，不能通过快速运行提交。");
            case QuickRunAvailability.NeedsConfirm when !request.Confirm:
                throw new BgiExternalException(BgiExternalErrorCodes.QuickRunNeedsConfirm,
                    $"条目“{item.Name}”需要确认：{status.ConfirmText ?? status.Text}确认仍要运行请传 confirm=true。");
        }

        // 确认路线时与页面“忽略刷新，全部再跑”相同；秘境和首领确认后照常进入
        var ignoresCooldown = request.IgnoresCooldown
                              || (request.Confirm && item.IsRoute && status.Availability == QuickRunAvailability.NeedsConfirm);
        QuickRunPreparation preparation;
        try
        {
            preparation = await quickRunService.PrepareAsync(item,
                new QuickRunOptions(ignoresCooldown, request.SkipsCharacterRoutes, routeOption, team, parameters),
                cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            // 临时路线方案、队伍或参数不合法属于请求错误
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, ex.Message, ex);
        }
        if (preparation.Plan is null)
        {
            throw new BgiExternalException(BgiExternalErrorCodes.QuickRunTeamMissing, DescribeTeamGap(preparation));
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
    /// 解析请求中的临时队伍选择；只引用已有战斗队伍或当前队伍、条件配置，不登记新队伍。
    /// </summary>
    /// <param name="team">请求中的临时队伍。</param>
    /// <returns>临时队伍选择；没有传时为 null。</returns>
    /// <exception cref="InvalidOperationException">来源未知或与队伍 ID 不匹配。</exception>
    private static QuickRunTeamChoice? ParseTemporaryTeam(BgiQuickRunTeamChoiceDto? team)
    {
        if (team is null) return null;
        if (string.IsNullOrWhiteSpace(team.Mode))
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest,
                "传 team 时必须同时传 mode，可用值：Team、Current、Condition。");
        if (!Enum.TryParse<QuickRunTeamMode>(team.Mode, true, out var mode) || !Enum.IsDefined(mode)
            || int.TryParse(team.Mode, out _))
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest,
                $"未知的队伍来源“{team.Mode}”，可用值：Team、Current、Condition。");
        var hasTeamId = !string.IsNullOrWhiteSpace(team.TeamId);
        if (hasTeamId && mode != QuickRunTeamMode.Team)
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, "只有 mode=Team 时才能传 teamId。");
        return new QuickRunTeamChoice(mode, mode == QuickRunTeamMode.Team && hasTeamId ? team.TeamId : null);
    }

    /// <summary>
    /// 解析请求中的临时参数；必须是 JSON 对象。
    /// </summary>
    /// <param name="parameters">请求中的临时参数。</param>
    /// <returns>临时参数；没有传时为 null。</returns>
    /// <exception cref="InvalidOperationException">不是 JSON 对象。</exception>
    private static JObject? ParseTemporaryParameters(JsonElement? parameters)
    {
        if (parameters is not { } value || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (value.ValueKind != JsonValueKind.Object)
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, "parameters 必须是 JSON 对象。");
        try
        {
            return JObject.Parse(value.GetRawText());
        }
        catch (Newtonsoft.Json.JsonException ex)
        {
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, "parameters 不是有效的 JSON 对象：" + ex.Message, ex);
        }
    }

    /// <summary>
    /// 批量提交快速运行：按顺序逐项提交，单项失败不影响其他项，在结果中逐项说明。
    /// </summary>
    /// <param name="request">批量请求，含每项与单次提交相同的请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>逐项提交结果与成功、失败数量。</returns>
    /// <exception cref="BgiExternalException">没有请求或数量超过上限。</exception>
    public async Task<BgiQuickRunBatchStartResultDto> StartBatchAsync(BgiQuickRunBatchStartRequest request,
        CancellationToken cancellationToken)
    {
        var runs = request.Runs ?? [];
        if (runs.Count == 0)
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, "runs 至少需要一个快速运行请求。");
        if (runs.Count > MaxBatchSize)
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, $"一次最多提交 {MaxBatchSize} 个快速运行请求。");

        // 1. 索引只需就绪一次；逐项提交时仍按单项规则校验
        await quickRunService.EnsureReadyAsync(cancellationToken).ConfigureAwait(false);
        var results = new List<BgiQuickRunBatchItemResultDto>(runs.Count);
        var succeeded = 0;
        for (var index = 0; index < runs.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var run = runs[index];
            try
            {
                var started = await StartAsync(run, cancellationToken).ConfigureAwait(false);
                succeeded++;
                results.Add(new BgiQuickRunBatchItemResultDto
                {
                    Index = index,
                    ItemKey = run.ItemKey,
                    Ok = true,
                    RunId = started.RunId,
                    Name = started.Name
                });
            }
            catch (BgiExternalException ex)
            {
                results.Add(new BgiQuickRunBatchItemResultDto
                {
                    Index = index,
                    ItemKey = run.ItemKey,
                    Ok = false,
                    Code = ex.Code,
                    Error = ex.Message
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                results.Add(new BgiQuickRunBatchItemResultDto
                {
                    Index = index,
                    ItemKey = run.ItemKey,
                    Ok = false,
                    Code = BgiExternalErrorCodes.InvalidRequest,
                    Error = ex.Message
                });
            }
        }

        return new BgiQuickRunBatchStartResultDto
        {
            Total = runs.Count,
            Succeeded = succeeded,
            Failed = runs.Count - succeeded,
            Results = results
        };
    }

    /// <summary>
    /// 单次批量提交允许的最大条目数。
    /// </summary>
    private const int MaxBatchSize = 50;

    /// <summary>
    /// 同步启用的远程脚本仓库，并在同步后重建快速运行索引；单个仓库失败时在结果中说明。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>同步结果。</returns>
    public async Task<BgiQuickRunRepositorySyncResultDto> SyncRepositoriesAsync(CancellationToken cancellationToken)
    {
        var result = await quickRunService.SyncRepositoriesAsync(cancellationToken).ConfigureAwait(false);
        return new BgiQuickRunRepositorySyncResultDto
        {
            Total = result.Total,
            Updated = result.Updated,
            Failures = result.Failures.Select(failure => new BgiQuickRunRepositoryFailureDto
            {
                Id = failure.Id,
                Name = failure.Name,
                Message = failure.Message
            }).ToArray(),
            HasRepository = result.HasRepository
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
    /// 查询最近的快速运行，包括已经结束的，按提交时间从新到旧排列。
    /// </summary>
    /// <param name="limit">最多返回条数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>运行说明。</returns>
    public async Task<IReadOnlyList<BgiQuickRunRunDto>> ListRunsAsync(int limit, CancellationToken cancellationToken)
    {
        await quickRunService.EnsureIndexAsync(cancellationToken).ConfigureAwait(false);
        limit = Math.Clamp(limit, 1, 200);
        return (await quickRunService.GetRecentRunsAsync(limit, cancellationToken).ConfigureAwait(false)).Select(ToDto).ToArray();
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
        try
        {
            return ToDto(await quickRunService.GetRunAsync(runId, cancellationToken).ConfigureAwait(false));
        }
        catch (KeyNotFoundException ex)
        {
            throw new BgiExternalException(BgiExternalErrorCodes.RunNotFound, ex.Message, ex);
        }
    }

    /// <summary>
    /// 等待一次快速运行进入最终状态；超时或取消时返回当前状态。等待只取消等待，不取消运行。
    /// </summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="timeoutSeconds">最长等待秒数，超出范围时按 1～300 截断。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>运行说明。</returns>
    public async Task<BgiQuickRunRunDto> WaitForRunAsync(string runId, int timeoutSeconds, CancellationToken cancellationToken)
    {
        await quickRunService.EnsureIndexAsync(cancellationToken).ConfigureAwait(false);
        timeoutSeconds = Math.Clamp(timeoutSeconds, 1, 300);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            try
            {
                return ToDto(await quickRunService.WaitForRunAsync(runId, timeout.Token).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // 等待超时后返回当前状态，调用方可继续等待
                return ToDto(await quickRunService.GetRunAsync(runId, cancellationToken).ConfigureAwait(false));
            }
        }
        catch (KeyNotFoundException ex)
        {
            throw new BgiExternalException(BgiExternalErrorCodes.RunNotFound, ex.Message, ex);
        }
    }

    /// <summary>
    /// 查询快速运行各用途当前的队伍选择与可选队伍。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>队伍选择与可选队伍。</returns>
    public async Task<BgiQuickRunTeamsDto> GetTeamsAsync(CancellationToken cancellationToken)
    {
        await quickRunService.EnsureReadyAsync(cancellationToken).ConfigureAwait(false);
        return BuildTeamsDto();
    }

    /// <summary>
    /// 修改快速运行某一用途的队伍选择。
    /// </summary>
    /// <param name="request">修改请求，指定用途与新的选择。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>修改后的队伍选择与可选队伍。</returns>
    /// <exception cref="InvalidOperationException">请求内容不合法或保存失败。</exception>
    public async Task<BgiQuickRunTeamsDto> UpdateTeamAsync(BgiQuickRunTeamUpdateRequest request, CancellationToken cancellationToken)
    {
        await quickRunService.EnsureReadyAsync(cancellationToken).ConfigureAwait(false);

        // 1. 解析用途
        if (!Enum.TryParse<QuickRunTeamSlot>(request.Purpose, true, out var slot) || !Enum.IsDefined(slot))
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest,
                $"未知的队伍用途“{request.Purpose}”，可用值：Combat、RouteCombat、Collect、Characters。");

        // 2. 解析特定角色要求
        var character = QuickRunNeeds.None;
        if (slot == QuickRunTeamSlot.Characters)
        {
            if (!TryParseCharacter(request.Character, out character))
                throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest,
                    $"未知的特定角色要求“{request.Character}”，可用值："
                    + string.Join("、", QuickRunNeedsExtensions.AllCharacters) + "。");
        }

        // 3. 解析新的队伍选择
        var choice = await ResolveTeamChoiceAsync(request, slot, cancellationToken).ConfigureAwait(false);

        // 4. 保存后返回最新状态；队伍不存在或选择不合法属于请求错误
        try
        {
            await quickRunService.SetTeamAsync(slot, character, choice, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, ex.Message, ex);
        }
        return BuildTeamsDto();
    }

    /// <summary>
    /// 把当前队伍选择整理成对外 DTO。
    /// </summary>
    private BgiQuickRunTeamsDto BuildTeamsDto()
    {
        var resolver = quickRunService.TeamResolver;
        var teams = quickRunService.Teams;
        var defaultTeam = teams.DefaultTeam;
        // “打秘境和首领”与页面一致：未确认时视为还没选，默认队伍没填游戏内队伍名时等于用当前队伍
        QuickRunTeamChoice? combat = !resolver.IsCombatReady ? null
            : defaultTeam.Setup.PartyName.Length == 0 ? new QuickRunTeamChoice(QuickRunTeamMode.Current)
            : new QuickRunTeamChoice(QuickRunTeamMode.Team, defaultTeam.Id);
        return new BgiQuickRunTeamsDto
        {
            HasPartyConditions = quickRunService.HasPartyConditions,
            DefaultTeamId = teams.DefaultTeamId,
            Teams = teams.Teams.Select(team => new BgiQuickRunCombatTeamDto
            {
                Id = team.Id,
                Name = team.Name,
                PartyName = team.Setup.PartyName,
                IsDefault = team.Id == teams.DefaultTeamId
            }).ToArray(),
            IsCombatReady = resolver.IsCombatReady,
            Combat = ToTeamState(combat, resolver),
            RouteCombat = ToTeamState(resolver.RouteCombat, resolver),
            Collect = ToTeamState(resolver.Collect, resolver),
            Characters = QuickRunNeedsExtensions.AllCharacters.Select(need => new BgiQuickRunCharacterTeamDto
            {
                Need = need.ToString(),
                Name = need.DescribeCharacters(),
                Team = ToTeamState(resolver.GetCharacter(need), resolver)
            }).ToArray()
        };
    }

    /// <summary>
    /// 把一次队伍选择整理成对外 DTO。
    /// </summary>
    private BgiQuickRunTeamStateDto ToTeamState(QuickRunTeamChoice? choice, QuickRunTeamResolver resolver)
        => choice is null
            ? new BgiQuickRunTeamStateDto { Mode = null, TeamId = null, Text = "还没选" }
            : new BgiQuickRunTeamStateDto
            {
                Mode = choice.Mode.ToString(),
                TeamId = choice.Mode == QuickRunTeamMode.Team ? choice.TeamId ?? quickRunService.Teams.DefaultTeamId : null,
                Text = resolver.Describe(choice)
            };

    /// <summary>
    /// 解析请求中的队伍选择；留空表示清除选择，填写队伍名时先检查并登记战斗队伍。
    /// </summary>
    private async Task<QuickRunTeamChoice?> ResolveTeamChoiceAsync(BgiQuickRunTeamUpdateRequest request, QuickRunTeamSlot slot,
        CancellationToken cancellationToken)
    {
        var hasPartyName = !string.IsNullOrWhiteSpace(request.PartyName);
        var hasMode = !string.IsNullOrWhiteSpace(request.Mode);
        var hasTeamId = !string.IsNullOrWhiteSpace(request.TeamId);
        if (hasPartyName && (hasMode || hasTeamId))
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, "填写 partyName 时不能同时传 mode 或 teamId。");
        if (hasPartyName)
        {
            try
            {
                return await quickRunService.GetOrAddPartyChoiceAsync(request.PartyName!, slot == QuickRunTeamSlot.Combat, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, ex.Message, ex);
            }
        }
        if (!hasMode && !hasTeamId) return null;
        if (!hasMode)
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, "传 teamId 时必须同时传 mode=Team。");
        if (!Enum.TryParse<QuickRunTeamMode>(request.Mode, true, out var mode) || !Enum.IsDefined(mode)
            || int.TryParse(request.Mode, out _))
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest,
                $"未知的队伍来源“{request.Mode}”，可用值：Team、Current、Condition。");
        if (hasTeamId && mode != QuickRunTeamMode.Team)
            throw new BgiExternalException(BgiExternalErrorCodes.InvalidRequest, "只有 mode=Team 时才能传 teamId。");
        return new QuickRunTeamChoice(mode, mode == QuickRunTeamMode.Team ? request.TeamId : null);
    }

    /// <summary>
    /// 解析特定角色要求名称；只接受枚举名称，不接受数字字符串或战斗要求。
    /// </summary>
    private static bool TryParseCharacter(string? value, out QuickRunNeeds need)
    {
        need = QuickRunNeeds.None;
        if (string.IsNullOrWhiteSpace(value) || int.TryParse(value, out _)) return false;
        if (!Enum.TryParse<QuickRunNeeds>(value, true, out var parsed)) return false;
        if (!QuickRunNeedsExtensions.AllCharacters.Contains(parsed)) return false;
        need = parsed;
        return true;
    }

    /// <summary>
    /// 停止或取消一次快速运行。
    /// </summary>
    /// <param name="runId">运行 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task StopAsync(string runId, CancellationToken cancellationToken)
    {
        await quickRunService.EnsureIndexAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await quickRunService.StopAsync(runId, cancellationToken).ConfigureAwait(false);
        }
        catch (KeyNotFoundException ex)
        {
            throw new BgiExternalException(BgiExternalErrorCodes.RunNotFound, ex.Message, ex);
        }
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
