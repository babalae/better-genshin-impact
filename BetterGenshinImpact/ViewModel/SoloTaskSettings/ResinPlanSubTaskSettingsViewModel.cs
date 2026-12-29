using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.ViewModel.Combat;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using BetterGenshinImpact.ViewModel.Resin;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.SoloTaskSettings;

/// <summary>
/// 体力计划子任务设置弹窗的草稿：按子任务参数 Schema 生成设置卡片，隐藏由体力计划决定或已在设置页选择的字段。
/// 战斗队伍与该任务专属设置页使用同一张卡片。
/// </summary>
public sealed partial class ResinPlanSubTaskSettingsViewModel : ObservableObject
{
    /// <summary>打开弹窗时的完整参数；隐藏字段原样保留。</summary>
    private readonly JObject _original;

    /// <summary>子任务完整参数 Schema，确认时用于校验。</summary>
    private readonly JObject _schema;

    /// <summary>窗口标题。</summary>
    public string Title { get; }

    /// <summary>弹窗顶部说明。</summary>
    public string Description { get; }

    /// <summary>可编辑的设置卡片。</summary>
    public IReadOnlyList<PuloniaOneDragonParameterFieldViewModel> Fields { get; }

    /// <summary>确认失败的原因；没有问题时为 null。</summary>
    [ObservableProperty] private string? _validationMessage;

    /// <summary>建立子任务设置草稿。</summary>
    /// <param name="spec">子任务设置说明。</param>
    /// <param name="schema">子任务参数的完整 Schema。</param>
    /// <param name="parameters">子任务当前参数。</param>
    /// <param name="resinDialogs">可选的树脂设置弹窗，供嵌套的树脂字段使用。</param>
    /// <param name="combatTeams">可选的战斗队伍目录与窗口入口。</param>
    /// <param name="planTeamId">计划默认战斗队伍；没有设置时为 null。</param>
    public ResinPlanSubTaskSettingsViewModel(ResinPlanSubTaskSpec spec, JObject schema, JObject parameters,
        IResinSettingsDialogs? resinDialogs = null, ICombatTeamService? combatTeams = null, string? planTeamId = null)
    {
        _schema = schema;
        _original = (JObject)parameters.DeepClone();
        Title = string.Format(I18nService.Instance.Translate("体力计划 · {0}的队伍与战斗"), spec.DisplayName);
        Description = "体力用在哪里在体力计划页面直接选择，这里只设置战斗队伍等执行细节；未修改的设置保持原值。";

        // 1. 只展示用户可以决定的字段
        var visible = (JObject)schema.DeepClone();
        if (visible["properties"] is JObject properties)
        {
            foreach (var hidden in spec.HiddenFields)
            {
                properties.Remove(hidden);
            }
        }

        // 2. 按可见字段生成卡片
        var definition = new PuloniaTaskDefinition
        {
            TaskType = PuloniaSoloTaskExecutor.ToTaskType(spec.TaskId),
            DisplayName = spec.DisplayName,
            ParameterSchema = visible
        };
        Fields = PuloniaTaskSettingsEditorViewModel.CreateFields(definition, _original, resinDialogs, combatTeams);
        foreach (var field in Fields)
        {
            field.CombatTeam?.SetPlanTeam(planTeamId);
        }
    }

    /// <summary>
    /// 按输入生成新的完整参数并校验。
    /// </summary>
    /// <returns>新的完整参数；输入无效时返回 null，并在 <see cref="ValidationMessage"/> 中说明原因。</returns>
    public JObject? TryBuild()
    {
        try
        {
            var result = (JObject)_original.DeepClone();
            foreach (var field in Fields.Where(field => field.HasChanges()))
            {
                if (field.BuildValue() is { } value)
                {
                    result[field.Name] = value;
                }
            }

            // 地脉花领取奖励后要从好感队切回战斗队伍，缺少队伍名时任务会拒绝执行
            if (!string.IsNullOrWhiteSpace(result.Value<string?>("friendship_team"))
                && Fields.FirstOrDefault(field => field.IsCombatTeam)?.CombatTeam?.EffectiveSetup is { } setup
                && string.IsNullOrWhiteSpace(setup.PartyName))
            {
                throw new FormatException(AutoLeyLineOutcropSettingsViewModel.FriendshipTeamHint);
            }

            PuloniaTaskValidator.ValidateParameters(result, _schema, Title);
            ValidationMessage = null;
            return result;
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or Newtonsoft.Json.JsonException
                                      or PuloniaTaskValidationException)
        {
            ValidationMessage = e.Message;
            return null;
        }
    }
}
