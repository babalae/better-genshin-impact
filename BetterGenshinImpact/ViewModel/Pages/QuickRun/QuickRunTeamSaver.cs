using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.QuickRun;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>队伍选择用在哪里。</summary>
public enum QuickRunTeamPurpose
{
    /// <summary>打秘境和首领，即全局默认战斗队伍。</summary>
    Combat,

    /// <summary>途中要战斗的路线。</summary>
    RouteCombat,

    /// <summary>采集路线。</summary>
    Collect,

    /// <summary>需要特定角色的路线。</summary>
    Characters,

    /// <summary>只用于一个条目。</summary>
    Entry
}

/// <summary>
/// 保存队伍选择：队伍本身经编辑会话写入战斗队伍目录，使打开中的任务计划同步刷新；用在哪里写入快速运行设置。
/// </summary>
/// <param name="service">快速运行服务。</param>
/// <param name="session">编辑会话。</param>
/// <param name="store">计划与设置存储，提供战斗队伍目录的草稿。</param>
public sealed class QuickRunTeamSaver(QuickRunService service, PuloniaPlanEditingSession session, PuloniaTaskStore store)
{
    /// <summary>保存一次队伍选择。</summary>
    /// <param name="picker">用户的选择。</param>
    /// <param name="purpose">用在哪里。</param>
    /// <param name="characters">特定角色要求，只在 <see cref="QuickRunTeamPurpose.Characters"/> 时使用。</param>
    /// <param name="entryKey">条目唯一键，只在 <see cref="QuickRunTeamPurpose.Entry"/> 时使用。</param>
    public async Task SaveAsync(QuickRunTeamPickerViewModel picker, QuickRunTeamPurpose purpose,
        QuickRunNeeds characters = QuickRunNeeds.None, string? entryKey = null)
    {
        // 1. 新增队伍或改变默认队伍时保存目录；以磁盘上的最新目录为底，避免覆盖其他窗口的修改
        var teams = await store.LoadCombatTeamsAsync();
        var count = teams.Teams.Count;
        var isCombat = purpose == QuickRunTeamPurpose.Combat;
        var choice = picker.Resolve(teams, isCombat);
        var isDefaultChanged = isCombat && choice is not null && QuickRunTeamEditor.SetDefault(teams, choice);
        if (isDefaultChanged || teams.Teams.Count != count) await session.SaveCombatTeamsAsync(teams);

        // 2. 记录用在哪里
        await service.UpdateAsync(settings =>
        {
            switch (purpose)
            {
                case QuickRunTeamPurpose.Combat:
                    // 选择“用当前队伍”时默认队伍可能没有变化，需要单独记录已经确认过
                    if (choice is not null) settings.Teams.IsCombatConfirmed = true;
                    break;
                case QuickRunTeamPurpose.RouteCombat:
                    settings.Teams.RouteCombat = choice;
                    break;
                case QuickRunTeamPurpose.Collect:
                    settings.Teams.Collect = choice;
                    break;
                case QuickRunTeamPurpose.Characters:
                    foreach (var need in characters.GetCharacters())
                        if (choice is null) settings.Teams.Characters.Remove(need);
                        else settings.Teams.Characters[need] = choice;
                    break;
                default:
                    settings.GetOrAddEntry(entryKey!).Team = choice;
                    break;
            }
        });
        await service.RefreshStateAsync();
    }
}
