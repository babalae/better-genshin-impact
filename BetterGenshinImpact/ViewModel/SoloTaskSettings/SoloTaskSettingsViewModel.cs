using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.ViewModel.Combat;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.SoloTaskSettings;

/// <summary>
/// 独立任务专属设置视图的公共基类：载入当前有效参数快照，应用时只提交真实变化的字段。
/// 不依赖任何宿主（任务计划节点、独立任务页），宿主负责提供快照并提交变化。
/// </summary>
public abstract class SoloTaskSettingsViewModel : ObservableObject
{
    /// <summary>专属界面已提供的参数；其余参数由宿主补充为设置卡片，避免专属界面遮蔽可用功能。</summary>
    public abstract string[] EditedParameterNames { get; }

    /// <summary>载入时的有效参数快照；变化收集与来源变化检测依赖它。</summary>
    protected JObject Original { get; }

    /// <summary>
    /// 任一输入（包括树脂入口、商品勾选等子行）发生变化时触发；即时生效的宿主据此立即提交，
    /// 先确认后提交的宿主可以忽略。
    /// </summary>
    public event EventHandler? Edited;

    /// <summary>战斗设置在任务参数中的键。</summary>
    protected const string CombatKey = "combat";

    /// <summary>战斗队伍卡片；任务不使用战斗队伍时为 null。</summary>
    public CombatTeamEntryViewModel? CombatTeam { get; private set; }

    /// <summary>保存当前有效参数快照，具体字段由派生类填充。</summary>
    /// <param name="original">当前有效参数；内部保存独立副本，调用方后续修改不影响快照。</param>
    protected SoloTaskSettingsViewModel(JObject original)
    {
        Original = (JObject)original.DeepClone();
        PropertyChanged += (_, _) => Edited?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>把子行的属性变化也转发为 <see cref="Edited"/>，派生类在填充子行后调用一次。</summary>
    /// <param name="items">可编辑的子行。</param>
    /// <param name="displayProperty">只用于显示的属性名，它的变化不是用户输入，不转发。</param>
    protected void TrackEdits(IEnumerable<INotifyPropertyChanged> items, string? displayProperty = null)
    {
        foreach (var item in items)
            item.PropertyChanged += (_, e) =>
            {
                if (displayProperty is null || e.PropertyName != displayProperty)
                    Edited?.Invoke(this, EventArgs.Empty);
            };
    }

    /// <summary>建立战斗队伍卡片并跟踪其选择，需要战斗队伍的派生类在构造时调用一次。</summary>
    /// <param name="capability">任务支持的战斗设置范围。</param>
    /// <param name="service">战斗队伍目录与窗口入口；隔离环境可以为空。</param>
    /// <param name="check">任务自己的附加检查，返回警示文字。</param>
    protected void InitializeCombatTeam(CombatSetupCapability capability, ICombatTeamService? service,
        Func<CombatSetup, string?>? check = null)
    {
        var entry = new CombatTeamEntryViewModel(capability, Original[CombatKey], service, check);
        // 目录或计划默认变化只刷新显示，不是用户输入，不能触发提交
        entry.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CombatTeamEntryViewModel.Value))
                Edited?.Invoke(this, EventArgs.Empty);
        };
        CombatTeam = entry;
    }

    /// <summary>战斗队伍有变化时写入变更；改回默认写入 null，使宿主能覆盖节点原来的选择。</summary>
    /// <param name="changes">接收变化的对象。</param>
    protected void WriteCombatTeam(JObject changes)
    {
        if (CombatTeam is { HasChanges: true } entry)
            changes[CombatKey] = entry.Value?.DeepClone() ?? JValue.CreateNull();
    }

    /// <summary>
    /// 宿主提供计划默认战斗队伍：建立设置后调用一次，计划默认或战斗队伍目录变化后再次调用；只刷新显示。
    /// </summary>
    /// <param name="planTeamId">计划默认战斗队伍；没有设置时为 null。</param>
    public virtual void SetPlanCombatTeam(string? planTeamId) => CombatTeam?.SetPlanTeam(planTeamId);

    /// <summary>把输入相对快照的真实变化写入 changes；由宿主的“应用设置”统一校验提交。</summary>
    /// <param name="changes">接收变化字段的对象，键为参数类的 snake_case 名称。</param>
    public abstract void CollectChanges(JObject changes);

    /// <summary>按名称返回快照中的原始参数，供来源变化检测。</summary>
    /// <param name="name">参数名。</param>
    /// <returns>快照中的值；不存在时为 null。</returns>
    public JToken? GetOriginalValue(string name) => Original[name];

    /// <summary>读取字符串参数；缺失或空值返回空字符串，与旧一条龙“留空”语义一致。</summary>
    /// <param name="values">参数对象。</param>
    /// <param name="name">参数名。</param>
    /// <returns>字符串值。</returns>
    protected static string ReadString(JObject values, string name) => values[name] switch
    {
        JValue value when value.Value is string text => text,
        JValue value when value.Value is not null => value.Value.ToString() ?? string.Empty,
        _ => string.Empty
    };

    /// <summary>读取布尔参数；缺失或类型不符返回回退值。</summary>
    /// <param name="values">参数对象。</param>
    /// <param name="name">参数名。</param>
    /// <param name="fallback">回退值。</param>
    /// <returns>布尔值。</returns>
    protected static bool ReadBool(JObject values, string name, bool fallback = false)
    {
        var token = values[name];
        return token is { Type: JTokenType.Boolean } ? token.Value<bool>() : fallback;
    }

    /// <summary>读取整数参数；缺失或类型不符返回回退值。</summary>
    /// <param name="values">参数对象。</param>
    /// <param name="name">参数名。</param>
    /// <param name="fallback">回退值。</param>
    /// <returns>整数值。</returns>
    protected static int ReadInt(JObject values, string name, int fallback = 0)
    {
        var token = values[name];
        return token is { Type: JTokenType.Integer } ? token.Value<int>() : fallback;
    }

    /// <summary>字符串输入与快照不同才写入变更。</summary>
    /// <param name="changes">接收变化的对象。</param>
    /// <param name="name">参数名。</param>
    /// <param name="original">快照值。</param>
    /// <param name="current">当前输入。</param>
    protected static void WriteString(JObject changes, string name, string original, string current)
    {
        if (!string.Equals(original, current, StringComparison.Ordinal)) changes[name] = current;
    }

    /// <summary>布尔输入与快照不同才写入变更。</summary>
    /// <param name="changes">接收变化的对象。</param>
    /// <param name="name">参数名。</param>
    /// <param name="original">快照值。</param>
    /// <param name="current">当前输入。</param>
    protected static void WriteBool(JObject changes, string name, bool original, bool current)
    {
        if (original != current) changes[name] = current;
    }

    /// <summary>整数输入与快照不同才写入变更。</summary>
    /// <param name="changes">接收变化的对象。</param>
    /// <param name="name">参数名。</param>
    /// <param name="original">快照值。</param>
    /// <param name="current">当前输入。</param>
    protected static void WriteInt(JObject changes, string name, int original, int current)
    {
        if (original != current) changes[name] = current;
    }

    /// <summary>当前值不在选项中时追加到末尾，外部导入的暂不可用选项仍能显示，用户可以主动改选。</summary>
    /// <param name="choices">基础选项。</param>
    /// <param name="current">当前值。</param>
    /// <returns>包含当前值的选项。</returns>
    protected static string[] WithCurrentChoice(string[] choices, string current)
        => string.IsNullOrEmpty(current) || choices.Contains(current, StringComparer.Ordinal) ? choices : [.. choices, current];
}
