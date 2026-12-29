using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using Newtonsoft.Json;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// 战斗队伍目录的读取与保存：目录是独立文件，不进入任何计划的撤销历史；保存后统一刷新全部打开文档。
/// </summary>
public partial class PuloniaPlanEditingSession
{
    /// <summary>当前已加载的战斗队伍目录；尚未加载或读取失败时为 null。</summary>
    internal PuloniaCombatTeamSettings? CombatTeams { get; private set; }

    /// <summary>
    /// 重新读取战斗队伍目录并刷新全部文档；读取失败时保留已加载的目录并返回原因，不影响计划加载。
    /// </summary>
    /// <returns>失败原因；成功时为 null。</returns>
    internal async Task<string?> ReloadCombatTeamsAsync()
    {
        try
        {
            SetCombatTeams(await _store.LoadCombatTeamsAsync());
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or InvalidOperationException or PuloniaTaskValidationException)
        {
            return "战斗队伍读取失败：" + ex.Message;
        }
    }

    /// <summary>换账号后改用新账号的战斗队伍；还没有读取过时不用处理，首次读取会使用当时的账号。</summary>
    private void OnCurrentAccountChanged(object? sender, EventArgs e)
    {
        if (CombatTeams is not null)
            _ = ReloadCombatTeamsAsync();
    }

    /// <summary>
    /// 保存整个战斗队伍目录并刷新全部文档。移除的队伍仍被打开中的计划（包括未保存的修改）使用时拒绝，
    /// 存储层再检查已保存的计划。
    /// </summary>
    /// <param name="settings">要保存的目录草稿。</param>
    /// <returns>保存后的新修订。</returns>
    /// <exception cref="InvalidOperationException">目录不合法、已被其他窗口或实例修改，或移除的队伍仍在使用。</exception>
    internal async Task<PuloniaCombatTeamSettings> SaveCombatTeamsAsync(PuloniaCombatTeamSettings settings)
    {
        foreach (var removed in CombatTeams?.Teams.Where(team => settings.Find(team.Id) is null) ?? [])
        {
            var usages = GetCombatTeamUsages(removed.Id);
            if (usages.Count > 0)
                throw new InvalidOperationException(
                    $"{string.Join("、", usages)} 仍在使用战斗队伍“{removed.Name}”，请先改掉后再删除。");
        }
        var saved = await _store.SaveCombatTeamsAsync(settings);
        SetCombatTeams(saved);
        return saved;
    }

    /// <summary>把一份战斗设置存为新的战斗队伍，供“另存为战斗队伍”使用。</summary>
    /// <param name="name">队伍名称。</param>
    /// <param name="setup">战斗设置。</param>
    /// <returns>新建的战斗队伍。</returns>
    /// <exception cref="InvalidOperationException">名称为空或重复，或目录已被其他窗口或实例修改。</exception>
    internal async Task<PuloniaCombatTeam> AddCombatTeamAsync(string name, CombatSetup setup)
    {
        // 以磁盘上的最新目录为底，避免其他实例刚新增的队伍造成修订冲突
        var settings = await _store.LoadCombatTeamsAsync();
        var team = new PuloniaCombatTeam { Name = name.Trim(), Setup = setup };
        settings.Teams.Add(team);
        await SaveCombatTeamsAsync(settings);
        return team;
    }

    /// <summary>列出使用指定战斗队伍的计划（包括未保存的修改）。</summary>
    /// <param name="teamId">战斗队伍 ID。</param>
    /// <returns>形如“计划“一条龙””的使用位置。</returns>
    internal IReadOnlyList<string> GetCombatTeamUsages(string teamId)
        => AllDocuments.Where(document => PuloniaCombatTeamResolver.UsesTeam(document.Plan, teamId))
            .Select(document => "计划“" + document.Name + "”").ToArray();

    /// <summary>替换已加载的目录并刷新全部文档的摘要和打开中的设置。</summary>
    private void SetCombatTeams(PuloniaCombatTeamSettings settings)
    {
        CombatTeams = settings;
        foreach (var document in AllDocuments)
            document.SetCombatTeams(settings);
    }
}
