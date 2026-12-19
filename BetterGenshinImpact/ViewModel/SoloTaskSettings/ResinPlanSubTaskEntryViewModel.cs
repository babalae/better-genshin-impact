using BetterGenshinImpact.ViewModel.Combat;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.SoloTaskSettings;

/// <summary>
/// 体力计划设置页中一个子任务的卡片草稿：参与开关、子任务参数与摘要。
/// 对应体力计划参数中的 <c>{ "enabled": ..., "param": { ... } }</c> 对象，提交时整体写回。
/// </summary>
public sealed partial class ResinPlanSubTaskEntryViewModel : ObservableObject
{
    /// <summary>载入时的整个子任务对象；缺失时为 null。</summary>
    private readonly JObject? _original;

    /// <summary>载入时的参与开关。</summary>
    private readonly bool _originalEnabled;

    /// <summary>载入时的子任务参数。</summary>
    private readonly JObject _originalParam;

    /// <summary>可选的子任务设置弹窗；隔离环境下只显示摘要。</summary>
    private readonly IResinPlanSettingsDialogs? _dialogs;

    /// <summary>可选的战斗队伍目录，用于摘要显示队伍名。</summary>
    private readonly ICombatTeamService? _combatTeams;

    /// <summary>计划默认战斗队伍；为空时使用全局默认。</summary>
    private string? _planTeamId;

    /// <summary>子任务设置说明。</summary>
    public ResinPlanSubTaskSpec Spec { get; }

    /// <summary>卡片标题。</summary>
    public string DisplayName => Spec.DisplayName;

    /// <summary>卡片说明。</summary>
    public string Description => Spec.Description;

    /// <summary>是否在体力计划中执行此任务。</summary>
    [ObservableProperty] private bool _enabled;

    /// <summary>子任务参数草稿；弹窗确认后整体替换。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private JObject _param;

    /// <summary>卡片摘要：实际使用的战斗队伍。</summary>
    public string Summary => "战斗队伍：" + CombatTeamText.Describe(Param["combat"], _planTeamId, _combatTeams?.Teams);

    /// <summary>是否可以打开子任务设置弹窗。</summary>
    public bool CanEdit => _dialogs is not null;

    /// <summary>从体力计划参数中读取子任务对象。</summary>
    /// <param name="spec">子任务设置说明。</param>
    /// <param name="original">体力计划的当前有效参数。</param>
    /// <param name="defaultEnabled">参数缺失时的参与开关。</param>
    /// <param name="dialogs">可选的子任务设置弹窗。</param>
    /// <param name="combatTeams">可选的战斗队伍目录。</param>
    public ResinPlanSubTaskEntryViewModel(ResinPlanSubTaskSpec spec, JObject original, bool defaultEnabled,
        IResinPlanSettingsDialogs? dialogs, ICombatTeamService? combatTeams = null)
    {
        Spec = spec;
        _dialogs = dialogs;
        _combatTeams = combatTeams;
        _original = original[spec.Key] as JObject;
        _originalEnabled = _original?["enabled"] is { Type: JTokenType.Boolean } enabled ? enabled.Value<bool>() : defaultEnabled;
        _originalParam = _original?["param"] as JObject ?? new JObject();
        _enabled = _originalEnabled;
        _param = (JObject)_originalParam.DeepClone();
    }

    /// <summary>读取一个文本或数字参数，供设置页直接展示。</summary>
    /// <param name="field">参数名。</param>
    /// <returns>参数文字；缺失或为 null 时为空字符串。</returns>
    public string GetText(string field) => Param[field] is JValue { Value: { } value } ? value.ToString() ?? string.Empty : string.Empty;

    /// <summary>修改一个参数；值没有变化时不产生编辑。</summary>
    /// <param name="field">参数名。</param>
    /// <param name="value">新值。</param>
    public void SetValue(string field, JToken value)
    {
        if (JToken.DeepEquals(Param[field], value))
        {
            return;
        }

        var edited = (JObject)Param.DeepClone();
        edited[field] = value;
        Param = edited;
    }

    /// <summary>计划默认战斗队伍或战斗队伍目录变化后刷新摘要。</summary>
    /// <param name="planTeamId">计划默认战斗队伍；没有设置时为 null。</param>
    public void SetPlanCombatTeam(string? planTeamId)
    {
        _planTeamId = planTeamId;
        OnPropertyChanged(nameof(Summary));
    }

    /// <summary>打开子任务设置弹窗；确定后只更新本页草稿，提交仍由宿主负责。</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Edit()
    {
        if (_dialogs?.EditSubTask(Spec, Param, _planTeamId) is { } edited)
        {
            Param = edited;
        }
    }

    /// <summary>开关或参数相对载入时变化时，整体写回子任务对象，保留对象中的其他字段。</summary>
    /// <param name="changes">接收变化的对象。</param>
    public void CollectChanges(JObject changes)
    {
        if (Enabled == _originalEnabled && JToken.DeepEquals(Param, _originalParam))
        {
            return;
        }

        var value = _original is null ? new JObject() : (JObject)_original.DeepClone();
        value["enabled"] = Enabled;
        value["param"] = Param.DeepClone();
        changes[Spec.Key] = value;
    }
}
