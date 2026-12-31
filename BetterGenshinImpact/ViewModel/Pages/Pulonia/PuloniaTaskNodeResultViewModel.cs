using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.ViewModel.Combat;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json.Linq;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// 一个任务的一次执行结果，只使用运行快照与真实结果，不读取已经编辑过的计划或资源。
/// 结果键由 <see cref="PuloniaTaskResultInterpreter"/> 解释，本类只负责格式化展示。
/// 一行显示任务名、原因、获得物与用时；展开后显示说明、结果和当时改过的设置。
/// </summary>
public sealed class PuloniaTaskNodeResultViewModel : ObservableObject
{
    /// <summary>
    /// 合并后的展示状态，状态文字、颜色与图标都由它派生。
    /// </summary>
    private readonly (string Text, string Bucket, PuloniaTaskRunStatusCategory Category) _status;

    /// <summary>
    /// 本次尝试的原始结果。
    /// </summary>
    public PuloniaTaskNodeResult Result { get; }

    /// <summary>
    /// 快照中的稳定节点地址。
    /// </summary>
    public string TaskAddress => Result.TaskAddress;

    /// <summary>
    /// 提交时固定的节点名称。
    /// </summary>
    public string TaskName => Result.TaskName;

    /// <summary>
    /// 节点尝试次数，供刷新后恢复选择。
    /// </summary>
    public int Attempt => Result.Attempt;

    /// <summary>
    /// 当前类型的中文名称。
    /// </summary>
    public string TypeText { get; }

    /// <summary>
    /// 合并调度状态与业务完成程度后的单一状态，例如“成功”“已执行，待核对”“路线 CD 中”。
    /// </summary>
    public string StatusText => _status.Text;

    /// <summary>
    /// 着色分类，供默认选中失败或待核对的节点。
    /// </summary>
    internal PuloniaTaskRunStatusCategory StatusCategory => _status.Category;

    /// <summary>
    /// 视图触发器使用的着色键，与运行状态共用同一套样式。
    /// </summary>
    public string StatusKind => PuloniaTaskHistoryText.CategoryKey(_status.Category);

    /// <summary>
    /// 状态图标；中性状态（跳过、停止）使用减号圆圈。
    /// </summary>
    public SymbolRegular StatusIcon => PuloniaTaskHistoryText.CategoryIcon(_status.Category, SymbolRegular.SubtractCircle24);

    /// <summary>
    /// 是否实际调用过执行器；未启用、起始任务之前和路线 CD 跳过的节点没有执行时间。
    /// </summary>
    public bool WasExecuted => Attempt > 0;

    /// <summary>
    /// 节点行右侧的耗时；未执行时为空。
    /// </summary>
    public string? DurationText => WasExecuted ? PuloniaTaskHistoryText.Duration(Result.FinishedAt - Result.StartedAt) : null;

    /// <summary>
    /// 展开后的一行说明：任务类型与执行时段，例如“自动秘境 · 04:31:02 – 04:40:11”。
    /// </summary>
    public string TimingText => WasExecuted
        ? $"{TypeText} · {Result.StartedAt.ToLocalTime():HH:mm:ss} – {Result.FinishedAt.ToLocalTime():HH:mm:ss}"
        : TypeText;

    /// <summary>
    /// 重试时的轮次标记，例如“第 2 次尝试”；首次尝试为空。
    /// </summary>
    public string? AttemptText => Attempt > 1 ? string.Format(I18nService.Instance.Translate("第 {0} 次尝试"), Attempt) : null;

    /// <summary>
    /// 没有成功时的原因，显示在任务名下方；成功的任务为空，保持简洁。
    /// </summary>
    public string? ReasonText => _status.Category == PuloniaTaskRunStatusCategory.Success || string.IsNullOrWhiteSpace(Result.Message)
        ? null
        : Result.Message;

    /// <summary>
    /// 本次识别到的获得物，例如“获得 原石 ×60”；没有识别到时为空。
    /// </summary>
    public string? GainText { get; }

    /// <summary>
    /// 展开后显示的执行说明：成功时执行器给出的文字；没有成功的原因已显示在任务名下方，不再重复。
    /// </summary>
    public string? DetailText => ReasonText is null && !string.IsNullOrWhiteSpace(Result.Message) ? Result.Message : null;

    /// <summary>
    /// 执行器正常结束但无法确认游戏结果时，提醒用户到游戏里核对；其余情况为空。
    /// </summary>
    public string? VerificationNote => Result.OutcomeKind == PuloniaTaskOutcomeKind.ExecutedUnverified
        ? I18nService.Instance.Translate("任务已经执行完，但无法自动确认游戏里的结果，请到游戏里核对。")
        : null;

    /// <summary>
    /// 类型专属的结果字段；执行器没有返回可展示的数据时为空。
    /// </summary>
    public IReadOnlyList<PuloniaTaskHistoryField> ResultFields { get; }

    /// <summary>
    /// 当次执行的资源文件与用户改过的设置；保持默认值的设置不列出，全部为默认时为空。
    /// </summary>
    public IReadOnlyList<PuloniaTaskHistoryField> SettingsFields { get; }

    /// <summary>
    /// 能否从这个任务重新执行：运行已结束；切换账号步骤由每次运行自动安排，不能作为起点。
    /// </summary>
    public bool CanStartFrom { get; }

    /// <summary>
    /// 从固定快照建立类型专属展示。
    /// </summary>
    /// <param name="result">节点尝试结果。</param>
    /// <param name="task">快照中的对应任务；快照不可读时为空，不显示当时的设置。</param>
    /// <param name="typeText">任务类型的中文名称。</param>
    /// <param name="isRunFinished">所属运行是否已经结束并写入历史。</param>
    public PuloniaTaskNodeResultViewModel(PuloniaTaskNodeResult result, PuloniaTaskPreparedTask? task,
        string typeText, bool isRunFinished)
    {
        Result = result;
        TypeText = typeText;
        CanStartFrom = isRunFinished && result.TaskType != "genshin.account.prepare";
        _status = PuloniaTaskHistoryText.AttemptStatus(result);
        GainText = PuloniaTaskHistoryText.Gains(I18nService.Instance.Translate("获得 "), PuloniaTaskResultInterpreter.ReadGains(result));
        ResultFields = PuloniaTaskResultInterpreter.ReadEntries(result)
            .Select(entry => new PuloniaTaskHistoryField(entry.Label, FormatValue(entry.Value)))
            .ToArray();
        SettingsFields = task is null ? [] : CreateSettingsFields(task);
    }

    /// <summary>
    /// 当次快照的资源文件与改过的设置；共享设置和战斗队伍带来的设置注明来源，任务自己的设置不注明。
    /// </summary>
    /// <param name="task">快照中的任务。</param>
    private static IReadOnlyList<PuloniaTaskHistoryField> CreateSettingsFields(PuloniaTaskPreparedTask task)
    {
        var fields = new List<PuloniaTaskHistoryField>();
        if (task.Path is not null)
            fields.Add(new PuloniaTaskHistoryField(PuloniaTaskResultInterpreter.GetResourcePathLabel(task.TaskType), task.Path));
        foreach (var parameter in task.Parameters.Properties())
        {
            if (!task.ParameterSources.TryGetValue(parameter.Name, out var origin) || IsDefaultSource(origin) || IsEmpty(parameter.Value))
                continue;
            // 参数中文名与编辑器共用同一份映射
            var source = DescribeParameterSource(origin) is { } text ? $"（{text}）" : "";
            fields.Add(new PuloniaTaskHistoryField(PuloniaTaskFieldNames.GetDisplayName(parameter.Name) + source,
                FormatValue(parameter.Value)));
        }
        // 体力计划等组合任务的战斗设置在嵌套参数里，来源单独列出
        foreach (var (path, origin) in task.ParameterSources.Where(item => item.Key.Contains('.')))
            if (CombatTeamText.DescribeRecordedSource(origin) is { } source)
                fields.Add(new PuloniaTaskHistoryField(
                    PuloniaTaskFieldNames.GetDisplayName(path.Split('.')[0]) + I18nService.Instance.Translate("的战斗队伍"), source));
        return fields;
    }

    /// <summary>参数是否保持默认值。</summary>
    /// <param name="source">快照中记录的参数来源。</param>
    private static bool IsDefaultSource(string source) => source.StartsWith("default", StringComparison.Ordinal);

    /// <summary>
    /// 把快照中记录的参数来源（settings、combat_team/层级/队伍名、节点地址）转换为用户能理解的说明；任务自身设置为空。
    /// </summary>
    /// <param name="source">快照中记录的参数来源。</param>
    private static string? DescribeParameterSource(string source)
        => CombatTeamText.DescribeRecordedSource(source) ?? (source == "settings" ? I18nService.Instance.Translate("共享设置") : null);

    /// <summary>
    /// 把结果或设置的值写成可读文字：对象逐行写成“名称：值”，数组用顿号连接，不展示 JSON。
    /// </summary>
    /// <param name="value">要展示的值。</param>
    private static string FormatValue(JToken value) => value switch
    {
        JObject item => string.Join("\n", item.Properties().Where(property => !IsEmpty(property.Value)).Select(FormatProperty)),
        JArray { Count: > 0 } items when items.All(item => item is JValue) => string.Join("、", items.Select(FormatValue)),
        JArray items => string.Join("\n", items.Select(item => FormatValue(item).Replace("\n", "，"))),
        { Type: JTokenType.Boolean } => value.Value<bool>() ? I18nService.Instance.Translate("是") : I18nService.Instance.Translate("否"),
        _ => value.ToString()
    };

    /// <summary>把对象的一个属性写成“名称：值”；值本身是对象时合并为一行。</summary>
    /// <param name="property">对象的属性。</param>
    private static string FormatProperty(JProperty property)
        => PuloniaTaskFieldNames.GetDisplayName(property.Name) + "：" + FormatValue(property.Value).Replace("\n", "，");

    /// <summary>值是否为空：null、空文字或空集合，不需要展示。</summary>
    /// <param name="value">要判断的值。</param>
    private static bool IsEmpty(JToken value)
        => value.Type == JTokenType.Null || value is JContainer { HasValues: false }
           || (value.Type == JTokenType.String && string.IsNullOrWhiteSpace(value.Value<string>()));
}
