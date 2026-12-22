using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.ViewModel.Combat;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>计划的默认战斗队伍与“完成后”设置，以及任务实际使用的战斗队伍说明；取值规则与运行准备共用。</summary>
public partial class PuloniaTaskPlanDocumentViewModel
{
    /// <summary>战斗队伍目录的只读副本，由编辑会话统一刷新；未加载时为 null。</summary>
    internal PuloniaCombatTeamSettings? CombatTeams { get; private set; }

    /// <summary>战斗队伍目录刷新后通知页面和打开中的设置窗口重新显示。</summary>
    internal event EventHandler? CombatTeamsChanged;

    /// <summary>计划默认战斗队伍；为空时使用全局默认。修改形成一次撤销记录并自动保存。</summary>
    internal string? CombatTeamId
    {
        get => _plan.CombatTeamId;
        set
        {
            if (_plan.CombatTeamId != value)
                ApplyMutation(() => _plan.CombatTeamId = value, null);
        }
    }

    /// <summary>计划的“完成后”设置；修改形成一次撤销记录并自动保存。</summary>
    internal PuloniaPlanCompletion Completion
    {
        get => _plan.Completion;
        set
        {
            if (_plan.Completion != value)
                ApplyMutation(() => _plan.Completion = value, null);
        }
    }

    /// <summary>
    /// 计划中是否有任务会用到默认战斗队伍：包含战斗设置的任务、共享设置选择了“使用战斗队伍”，或引用的其他计划。
    /// 已经选择了默认队伍时也视为用到。
    /// </summary>
    internal bool UsesCombatTeams => CombatTeamId is not null || EnumerateNodes().Any(node =>
        UsesTeamSource(node.Model.Settings)
        || node.Model.ProfileId is { } profileId && FindProfile(profileId) is { } profile && UsesTeamSource(profile.Settings)
        || (node.IsLeaf ? GetDefinition(node.Model)?.CombatSetupPaths.Count > 0 : node.Model.Source?.Kind == "plan"));

    /// <summary>共享设置是否选择了“使用战斗队伍”。</summary>
    private static bool UsesTeamSource(JObject settings)
        => settings[PuloniaSettingCatalog.PartySourceKey] is JValue { Value: PuloniaTaskCommonSettings.TeamPartySource };

    /// <summary>更新战斗队伍目录，并立即刷新摘要和打开中的设置。</summary>
    /// <param name="settings">最新目录；未加载时为 null。</param>
    internal void SetCombatTeams(PuloniaCombatTeamSettings? settings)
    {
        CombatTeams = settings;
        RefreshConfigurationSummaries();
        CombatTeamsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>逐个战斗设置位置列出实际生效的设置及来源，供“有效参数与来源”显示。</summary>
    /// <param name="task">叶子任务。</param>
    /// <param name="parameters">任务的有效参数。</param>
    /// <returns>每个位置一行；目录未加载时为空。</returns>
    private IEnumerable<PuloniaTaskEffectiveParameterViewModel> DescribeCombatSources(PuloniaTask task, JObject parameters)
    {
        if (CombatTeams is not { } teams || GetDefinition(task) is not { } definition)
            yield break;
        foreach (var path in definition.CombatSetupPaths)
        {
            string value;
            string source;
            try
            {
                var resolution = PuloniaCombatTeamResolver.Resolve(PuloniaParameterResolver.GetPath(parameters, path), CombatTeamId, teams);
                value = resolution.Setup is { } setup
                    ? PuloniaCombatTeamResolver.ToParameter(setup).ToString(Formatting.None)
                    : "引用的战斗队伍已不存在";
                source = CombatTeamText.DescribeSource(resolution);
            }
            catch (JsonException ex)
            {
                value = ex.Message;
                source = "本任务单独设置，内容无效";
            }
            yield return new PuloniaTaskEffectiveParameterViewModel(path, value, source);
        }

        // 地图追踪和 JS 使用战斗队伍时，队伍名和战斗设置显示展开后的值
        if (!PuloniaCombatTeamResolver.UsesHostTeam(parameters))
            yield break;
        var expanded = (JObject)parameters.DeepClone();
        string? problem = null;
        var hostSource = string.Empty;
        try
        {
            hostSource = CombatTeamText.DescribeRecordedSource(
                PuloniaCombatTeamResolver.ExpandHostSettings(expanded, CombatTeamId, teams, task.Name)!)!;
        }
        catch (PuloniaTaskValidationException ex)
        {
            problem = ex.Message;
        }
        foreach (var name in new[] { "party_name", "auto_fight_config" })
            yield return new PuloniaTaskEffectiveParameterViewModel(name,
                problem ?? expanded[name]!.ToString(Formatting.None), problem is null ? hostSource : "共享设置");
    }
}
