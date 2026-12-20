using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.ViewModel.Combat;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 共享设置中的战斗队伍：提供可选择的队伍，并在“使用战斗队伍”时说明由队伍决定的各项实际取什么值。
/// </summary>
public partial class PuloniaSharedSettingsEditorViewModel
{
    /// <summary>战斗队伍目录；未加载时为 null。</summary>
    private readonly PuloniaCombatTeamSettings? _combatTeams;

    /// <summary>计划默认战斗队伍；编辑方案或计划没有设置时为 null。</summary>
    private string? PlanTeamId => (_target as PuloniaNodeSharedSettingsTarget)?.Document.CombatTeamId;

    /// <summary>生成“战斗队伍”一项的选项：默认队伍和目录中的每一支队伍。</summary>
    private IReadOnlyList<PuloniaSettingChoice> BuildCombatTeamChoices()
    {
        var defaultName = _combatTeams is null ? null
            : PuloniaCombatTeamResolver.ResolveHostTeam(null, PlanTeamId, _combatTeams).Team?.Name ?? CombatTeamText.Missing;
        var choices = new List<PuloniaSettingChoice> { new(string.Empty, defaultName is null ? "默认" : $"默认（{defaultName}）") };
        choices.AddRange((_combatTeams?.Teams ?? []).Select(team => new PuloniaSettingChoice(team.Id, team.Name)));
        return choices;
    }

    /// <summary>选择了“使用战斗队伍”时，在被队伍决定的各项下写出队伍名和实际取值，避免把灰显的旧值当成生效值。</summary>
    private void DescribeCombatTeamValues()
    {
        if (_combatTeams is null || ValueOf(PuloniaSettingCatalog.PartySourceKey) is not JValue { Value: PuloniaTaskCommonSettings.TeamPartySource })
            return;
        var resolution = PuloniaCombatTeamResolver.ResolveHostTeam(
            ValueOf(PuloniaSettingCatalog.PartyTeamKey)?.Value<string?>(), PlanTeamId, _combatTeams);
        if (resolution is not { Team: { } team, Setup: { } setup })
            return;
        var values = PuloniaCombatTeamResolver.ToSharedSettings(setup);
        foreach (var row in _rows.Where(row => values.ContainsKey(row.Key)))
            row.DisabledReason = $"由战斗队伍“{team.Name}”决定：{PuloniaSharedSettingText.Format(row.Key, values[row.Key])}";
    }
}
