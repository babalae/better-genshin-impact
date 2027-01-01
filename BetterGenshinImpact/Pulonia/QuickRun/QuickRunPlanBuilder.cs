using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>把条目和用户的设置转换为不保存的临时计划；只做转换，不读写文件。</summary>
public static class QuickRunPlanBuilder
{
    /// <summary>自动秘境、自动首领讨伐与自动地脉花的任务类型。</summary>
    public const string DomainTaskType = "solo.auto_domain", BossTaskType = "solo.auto_boss", LeyLineTaskType = "solo.auto_ley_line_outcrop";

    /// <summary>执行秘境、首领或地脉花条目的独立任务类型。</summary>
    /// <param name="kind">条目种类。</param>
    /// <returns>任务类型。</returns>
    public static string GetSoloTaskType(QuickRunItemKind kind) => kind switch
    {
        QuickRunItemKind.Boss => BossTaskType,
        QuickRunItemKind.LeyLine => LeyLineTaskType,
        _ => DomainTaskType
    };

    /// <summary>生成运行一个条目的临时计划。</summary>
    /// <param name="item">条目。</param>
    /// <param name="entry">用户的设置。</param>
    /// <param name="route">路线的运行内容；不是路线时为 null。</param>
    /// <returns>临时计划。</returns>
    public static PuloniaTaskPlan Build(QuickRunItem item, QuickRunEntry entry, QuickRunRoutePlan? route)
    {
        var name = GetRunName(item);
        var task = item.Kind switch
        {
            QuickRunItemKind.Script => new PuloniaTask { TaskType = "javascript", Resource = item.Script!.Resource, Parameters = BuildScriptParameters(entry) },
            _ when item.IsCombat => new PuloniaTask { TaskType = GetSoloTaskType(item.Kind), Parameters = BuildSoloParameters(item, entry) },
            _ when item.IsRoute => BuildRouteTask(entry, route ?? throw new ArgumentNullException(nameof(route))),
            _ => throw new InvalidOperationException($"“{item.Name}”不能在快速运行中执行。")
        };
        // 节点 ID 由条目唯一键派生：首领累计领奖次数按计划和节点记录，每次运行必须相同
        task.Id = GetTaskId(item);
        task.Name = name;
        return new PuloniaTaskPlan
        {
            Id = PuloniaId.QuickRunPlanId,
            Name = name,
            RootTask = new PuloniaTask { Id = ShortId.FromText("tsk", "quick_run"), Name = name, Children = [task] }
        };
    }

    /// <summary>条目在临时计划中的节点 ID，也用于从运行记录找回条目。</summary>
    /// <param name="item">条目。</param>
    /// <returns>节点 ID。</returns>
    public static string GetTaskId(QuickRunItem item) => ShortId.FromText("tsk", item.Key);

    /// <summary>运行状态和执行记录中显示的名称；怪物掉落的标题列了三种材料，改用怪物名称。</summary>
    /// <param name="item">条目。</param>
    /// <returns>名称。</returns>
    public static string GetRunName(QuickRunItem item)
        => item.Kind == QuickRunItemKind.Monster && item.Routes.Count > 0 && item.Source != "怪物" ? item.Source : item.Name;

    /// <summary>秘境、首领和地脉花的参数：用户改过的内容加上条目固定的目标，其余由任务的默认参数补齐。</summary>
    /// <param name="item">条目。</param>
    /// <param name="entry">用户的设置。</param>
    /// <returns>任务参数。</returns>
    public static JObject BuildSoloParameters(QuickRunItem item, QuickRunEntry entry)
    {
        var parameters = (JObject?)entry.Parameters?.DeepClone() ?? new JObject();
        if (item.Kind is QuickRunItemKind.Boss or QuickRunItemKind.LeyLine)
        {
            parameters[item.Kind == QuickRunItemKind.Boss ? "boss_name" : "ley_line_outcrop_type"] = item.Target;
            return parameters;
        }

        parameters["domain_name"] = item.Target;
        // 周日和限时全开时三组材料都能选，按材料所在的组自动选择，用户不必理解这个序号
        if (item.DropGroup is { } group) parameters["sunday_selected_value"] = group.Group.ToString();
        return parameters;
    }

    /// <summary>脚本参数：用户填写的脚本设置。</summary>
    private static JObject BuildScriptParameters(QuickRunEntry entry)
        => entry.Parameters is { Count: > 0 } settings ? new JObject { ["settings"] = settings.DeepClone() } : new JObject();

    /// <summary>
    /// 路线：整套方案用目录引用，作者更新后自动跟上；跳过部分路线时展开成具体文件。
    /// 一条失败后继续下一条，切换队伍失败则由任务服务停止整次运行。
    /// </summary>
    private static PuloniaTask BuildRouteTask(QuickRunEntry entry, QuickRunRoutePlan route)
    {
        var task = new PuloniaTask
        {
            TaskType = "group",
            Settings = BuildTeamSettings(route.Team),
            Policy = new PuloniaTaskPolicy { FailureBehavior = "continue" }
        };
        // 忽略刷新只对这次运行生效：在临时计划中关闭路线 CD 检查，完成后仍会记录
        if (route.IgnoresCooldown)
            task.Settings[PuloniaSettingCatalog.RouteCooldownKey] = new JObject
            {
                ["mode"] = PuloniaRouteCooldown.FormatMode(PuloniaRouteRefreshMode.Disabled)
            };

        if (route.Routes is null)
            task.Source = new PuloniaTaskSource
            {
                Kind = "directory", Resource = route.Option.Directory, TaskType = "pathing", Recursive = route.Option.IsRecursive
            };
        else
            task.Children.AddRange(route.Routes.Select(item => new PuloniaTask
            {
                Id = PuloniaId.FromResourcePath(item.Resource.ScopeKey), Name = item.Name, TaskType = "pathing", Resource = item.Resource
            }));
        return task;
    }

    /// <summary>把队伍选择写成共享设置；三种方式都明确写出。</summary>
    /// <param name="team">队伍选择。</param>
    /// <returns>共享设置。</returns>
    internal static JObject BuildTeamSettings(QuickRunTeamChoice team) => team.Mode switch
    {
        QuickRunTeamMode.Team => new JObject
        {
            [PuloniaSettingCatalog.PartySourceKey] = PuloniaTaskCommonSettings.TeamPartySource,
            [PuloniaSettingCatalog.PartyTeamKey] = team.TeamId ?? string.Empty
        },
        QuickRunTeamMode.Condition => new JObject { [PuloniaSettingCatalog.PartySourceKey] = PuloniaTaskCommonSettings.ConditionPartySource },
        _ => new JObject
        {
            [PuloniaSettingCatalog.PartySourceKey] = PuloniaTaskCommonSettings.FixedPartySource,
            [PuloniaSettingCatalog.PartyNameKey] = string.Empty
        }
    };
}

/// <summary>一次路线运行的内容。</summary>
/// <param name="Option">路线方案。</param>
/// <param name="Team">使用的队伍。</param>
/// <param name="IgnoresCooldown">没刷新的路线是否也跑。</param>
/// <param name="Routes">只跑其中一部分路线；为 null 时跑整套方案。</param>
public sealed record QuickRunRoutePlan(QuickRunRouteOption Option, QuickRunTeamChoice Team, bool IgnoresCooldown,
    IReadOnlyList<QuickRunRoute>? Routes = null);
