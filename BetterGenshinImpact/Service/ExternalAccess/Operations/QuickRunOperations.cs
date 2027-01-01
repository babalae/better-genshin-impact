using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.GameHosting;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>搜索参数。</summary>
/// <param name="Q">搜索文字。</param>
/// <param name="Limit">最多返回的条数。</param>
public sealed record SearchQuickRunRequest([property: Description("材料、角色、武器、秘境、首领或脚本的名称")] string Q,
    [property: Description("最多返回多少条，默认 20")] int Limit = 20);

/// <summary>可以快速运行的一项内容。</summary>
/// <param name="Key">标识，用于启动。</param>
/// <param name="Name">名称。</param>
/// <param name="Kind">种类。</param>
/// <param name="Source">来源，例如秘境名称。</param>
/// <param name="Availability">能不能运行。</param>
/// <param name="StatusText">状态说明，例如“可跑 4/6 条”。</param>
/// <param name="ConfirmText">需要确认时的说明。</param>
public sealed record QuickRunItemDto(string Key, string Name, QuickRunItemKind Kind, string Source,
    QuickRunAvailability Availability, string StatusText, string? ConfirmText);

/// <summary>启动快速运行的参数。</summary>
/// <param name="Key">条目标识。</param>
/// <param name="IgnoresCooldown">没刷新的路线是否也跑。</param>
/// <param name="SkipsCharacterRoutes">是否跳过需要特定角色的路线。</param>
/// <param name="Confirmed">是否已确认。</param>
public sealed record StartQuickRunRequest([property: Description("条目标识，取自 quickRun.search")] string Key,
    [property: Description("没刷新的路线也跑")] bool IgnoresCooldown = false,
    [property: Description("跳过需要特定角色的路线")] bool SkipsCharacterRoutes = false,
    [property: Description("材料没刷新或秘境没开放时，确认后传 true 仍然运行")] bool Confirmed = false);

/// <summary>新开始的计划运行。</summary>
/// <param name="RunId">运行 ID。</param>
public sealed record RunStartedDto(string RunId);

/// <summary>快速运行：按名称找到材料、秘境、首领或脚本并直接运行。</summary>
public sealed class QuickRunOperations(QuickRunService service, AccountRunScheduler scheduler) : IExternalOperations
{
    /// <summary>搜索可以运行的内容。</summary>
    [ExternalOperation("quickRun.search", ExternalEffect.Read, "按名称搜索可以快速运行的内容；搜索角色或武器时返回它们需要的材料", Permission = ExternalPermission.Tasks)]
    public async Task<IReadOnlyList<QuickRunItemDto>> SearchAsync(SearchQuickRunRequest request, ExternalAccount account, CancellationToken ct)
    {
        var quickRun = await LoadAsync(account, ct).ConfigureAwait(false);
        return quickRun.Index.Search(request.Q, key => quickRun.Settings.Entries.ContainsKey(key))
            .SelectMany(result => ExpandItems(quickRun, result)).DistinctBy(item => item.Key).Take(request.Limit).Select(item => ToDto(quickRun, item)).ToArray();
    }

    /// <summary>运行一项内容。</summary>
    [ExternalOperation("quickRun.start", ExternalEffect.Control, "为账号运行一项内容，返回运行 ID；游戏没有打开时自动打开，已有任务时排队，之后用 runs.get 查看进度",
        Permission = ExternalPermission.Tasks, StartsBackgroundWork = true)]
    public async Task<RunStartedDto> StartAsync(StartQuickRunRequest request, ExternalAccount account, CancellationToken ct)
    {
        var quickRun = await LoadAsync(account, ct).ConfigureAwait(false);
        var item = quickRun.Index.Find(request.Key) ?? throw new KeyNotFoundException("没有这个条目，请重新搜索。");

        // 1. 检查现在能不能运行；确认重跑没刷新的路线等同于忽略刷新时间
        var status = quickRun.GetStatus(item);
        var needsConfirm = status.Availability == QuickRunAvailability.NeedsConfirm && !(item.IsRoute && request.IgnoresCooldown);
        if (needsConfirm && !request.Confirmed)
        {
            throw new ExternalAccessException(ExternalErrorCodes.NeedsConfirm, status.ConfirmText ?? status.Text);
        }

        if (status.Availability is not (QuickRunAvailability.Ready or QuickRunAvailability.NeedsConfirm))
        {
            throw new InvalidOperationException($"“{item.Name}”不能快速运行：{status.Text}。");
        }

        // 2. 检查队伍并提交
        var ignoresCooldown = request.IgnoresCooldown || needsConfirm && item.IsRoute;
        var preparation = await quickRun.PrepareAsync(item, new QuickRunOptions(ignoresCooldown, request.SkipsCharacterRoutes), ct)
            .ConfigureAwait(false);
        if (preparation.Plan is null)
        {
            throw new ExternalAccessException(ExternalErrorCodes.NeedsInput, "还没有选过这个用途的队伍，请先在软件的快速运行页面运行一次并选择队伍。",
                new { gap = preparation.Gap, preparation.AffectedRoutes, preparation.TotalRoutes });
        }

        var runs = await scheduler.SubmitAsync(new AccountRunRequest(PuloniaTaskRequest.CreateQuickRun(), [account.Id]) { Plan = preparation.Plan }, ct: ct)
            .ConfigureAwait(false);
        await quickRun.RecordStartedAsync(preparation, runs[0], ct).ConfigureAwait(false);
        return new RunStartedDto(runs[0]);
    }

    /// <summary>取得账号的快速运行，并读取最新的设置和脚本索引；养成资料使用已有内容，不等待网络。</summary>
    private async Task<QuickRunService> LoadAsync(ExternalAccount account, CancellationToken ct)
    {
        var quickRun = service.ForAccount(account.Id);
        await quickRun.RefreshStateAsync(ct).ConfigureAwait(false);
        await quickRun.RefreshIndexAsync(false, ct).ConfigureAwait(false);
        return quickRun;
    }

    /// <summary>把搜索结果展开为可以运行的条目：角色和武器展开为所需材料。</summary>
    private static IEnumerable<QuickRunItem> ExpandItems(QuickRunService quickRun, QuickRunSearchResult result)
    {
        if (result.Character is { } character)
        {
            var materials = quickRun.Index.GetMaterials(character);
            return materials.Talents.Concat(materials.Ascension);
        }

        return result.Weapon is { } weapon ? quickRun.Index.GetMaterials(weapon)
            : result.Item is { } item ? [item]
            : [];
    }

    /// <summary>转换为对外数据。</summary>
    private static QuickRunItemDto ToDto(QuickRunService quickRun, QuickRunItem item)
    {
        var status = quickRun.GetStatus(item);
        return new QuickRunItemDto(item.Key, item.Name, item.Kind, item.Source, status.Availability, status.Text, status.ConfirmText);
    }
}
