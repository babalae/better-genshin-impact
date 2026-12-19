using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.ViewModel.Combat;
using CommunityToolkit.Mvvm.Input;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 共享设置“战斗”类别中的“从战斗队伍填入”：把队伍名、策略和打法复制为共享设置，供地图追踪、JS 和自动战斗使用。
/// 只复制一次，之后修改战斗队伍不影响这里。
/// </summary>
public partial class PuloniaSharedSettingsEditorViewModel
{
    /// <summary>战斗队伍目录；未加载时为 null。</summary>
    private readonly PuloniaCombatTeamSettings? _combatTeams;

    /// <summary>“从战斗队伍填入”的菜单内容，窗口打开期间不变。</summary>
    public IReadOnlyList<CombatTeamOptionViewModel> CombatTeamFillOptions { get; }

    /// <summary>是否显示“从战斗队伍填入”：正在查看“战斗”类别，并且编辑对象使用战斗策略。</summary>
    public bool CanFillFromCombatTeam => IsEditable && string.IsNullOrWhiteSpace(SearchText)
        && CombatTeamFillOptions.Count > 0 && SelectedCategory?.Category.Id == PuloniaSettingCatalog.FightCategory;

    /// <summary>为每支战斗队伍生成一个菜单项；叶子任务不使用战斗设置时为空。</summary>
    private IReadOnlyList<CombatTeamOptionViewModel> BuildCombatTeamFillOptions()
        => _combatTeams is null || _rows.All(row => row.Key != FightKey("strategy_name"))
            ? []
            : _combatTeams.Teams.Select(team => new CombatTeamOptionViewModel
            {
                Header = team.Name,
                Command = new RelayCommand(() => FillFromCombatTeam(team))
            }).ToArray();

    /// <summary>把战斗队伍的内容写成本节点（或方案）的修改，只写编辑对象使用的设置项。</summary>
    /// <param name="team">来源战斗队伍。</param>
    private void FillFromCombatTeam(PuloniaCombatTeam team)
    {
        if (!IsEditable)
            return;
        var allowed = _rows.Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
        var values = ToSharedSettings(team.Setup);
        foreach (var name in values.Properties().Select(property => property.Name).Where(name => !allowed.Contains(name)).ToArray())
            values.Remove(name);
        try
        {
            _target.SetMany(values);
            Message = $"已从“{team.Name}”填入 {values.Count} 项；之后修改战斗队伍不影响这里。";
        }
        catch (Exception ex) when (ex is PuloniaTaskValidationException or InvalidOperationException)
        {
            Message = "填入失败：" + ex.Message;
        }
    }

    /// <summary>战斗设置到共享设置项的对应关系。</summary>
    /// <param name="setup">战斗设置。</param>
    /// <returns>设置项 ID 到值；没有填写队伍名时不改动队伍设置，没有盾奶位时不写它的附属设置。</returns>
    internal static JObject ToSharedSettings(CombatSetup setup)
    {
        var values = new JObject
        {
            [FightKey("strategy_name")] = setup.Strategy,
            [FightKey("action_scheduler_by_cd")] = setup.ActionSchedulerByCd,
            [FightKey("guardian_avatar")] = setup.GuardianAvatar
        };
        if (!string.IsNullOrWhiteSpace(setup.PartyName))
            values[PuloniaSettingCatalog.PartyCategory + ".party_name"] = setup.PartyName;
        if (!string.IsNullOrWhiteSpace(setup.GuardianAvatar))
        {
            values[FightKey("guardian_combat_skip")] = setup.GuardianCombatSkip;
            values[FightKey("burst_enabled")] = setup.GuardianBurstEnabled;
            values[FightKey("guardian_avatar_hold")] = setup.GuardianAvatarHold;
        }
        return values;
    }

    /// <summary>“战斗”类别的设置项 ID。</summary>
    private static string FightKey(string name) => PuloniaSettingCatalog.FightCategory + "." + name;
}
