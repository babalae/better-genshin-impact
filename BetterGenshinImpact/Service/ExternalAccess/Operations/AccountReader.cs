using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.GameHosting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>汇总全部账号的状态，供查询和事件共用。</summary>
/// <param name="accounts">账号目录。</param>
/// <param name="games">各账号的游戏。</param>
/// <param name="scheduler">运行调度，提供还没有开始的计划。</param>
public sealed class AccountReader(IPuloniaAccountService accounts, Lazy<AccountGameService> games, Lazy<AccountRunScheduler> scheduler)
{
    /// <summary>读取全部账号，与账号列表的顺序相同。</summary>
    /// <param name="ct">取消令牌。</param>
    public async Task<IReadOnlyList<AccountDto>> ListAsync(CancellationToken ct)
    {
        var profiles = (await accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts;
        var queued = scheduler.Value.GetUnfinished().Where(run => run.Status == PuloniaTaskRunStatus.Queued)
            .CountBy(run => run.AccountId ?? string.Empty).ToDictionary(StringComparer.Ordinal);
        return profiles.Select(profile => Create(profile, games.Value.Find(profile.Id), queued.GetValueOrDefault(profile.Id))).ToArray();
    }

    /// <summary>合并账号资料和游戏的状态。</summary>
    private static AccountDto Create(PuloniaGenshinAccountProfile profile, AccountGame? game, int queuedRuns)
        => new(profile.Id, profile.Name, profile.Uid, profile.ServerTimeZone, game is { IsOpen: true } ? game.Place : profile.Place,
            game?.State ?? GameState.Closed, game?.Report.Activity is { } activity ? Create(activity) : null,
            queuedRuns + (game?.Report.QueuedRuns ?? 0), game?.Report.Error, game is { IsReconnecting: true });

    /// <summary>转换正在做的任务。</summary>
    private static AccountActivityDto Create(GameActivity activity) => new(activity.Kind, activity.Id, activity.Name, activity.IsPaused,
        activity.StartedAt, activity.TaskName, activity.Index, activity.Total, activity.LoginRequest);
}
