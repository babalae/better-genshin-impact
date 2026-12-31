using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 由执行器提供的任务类型、默认参数及校验说明。
/// </summary>
public sealed class PuloniaTaskDefinition
{
    /// <summary>
    /// 面向用户展示的能力名称。
    /// </summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>
    /// 面向用户展示的能力用途说明。
    /// </summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>
    /// 此能力执行前是否必须准备游戏会话并独占任务输入。
    /// </summary>
    public bool RequiresGameSession { get; init; }

    /// <summary>
    /// 相对资源路径的默认根目录；为空时使用本次构建的基础目录。
    /// </summary>
    public string? ResourceBaseDirectory { get; init; }

    /// <summary>
    /// 任务类型。
    /// </summary>
    public string TaskType { get; init; } = string.Empty;

    /// <summary>
    /// 绑定的资源标识；JS 必须填写，并与节点 Path 一致。
    /// </summary>
    public string? ResourceId { get; init; }

    /// <summary>
    /// 参数格式版本。
    /// </summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>
    /// 类型默认参数。
    /// </summary>
    public JObject DefaultParameters { get; init; } = new();

    /// <summary>
    /// 受支持的 JSON Schema 子集：type、properties、required、additionalProperties、items、enum、minimum。
    /// </summary>
    public JObject ParameterSchema { get; init; } = new() { ["type"] = "object" };

    /// <summary>
    /// 本能力使用的共享设置：设置项 ID 到参数路径（点分隔）。未绑定的设置项对本能力不生效；
    /// 被绑定覆盖的顶层参数不接受节点任务参数或调用覆盖直接写入。
    /// </summary>
    public IReadOnlyDictionary<string, string> SettingBindings { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// 参数中战斗设置所在的位置（点分隔），例如秘境为 <c>combat</c>，体力计划为 <c>domain.param.combat</c> 等四处。
    /// 这些位置可以引用战斗队伍、单独设置或不填，由 <see cref="Services.PuloniaCombatTeamResolver"/> 在运行准备时展开；
    /// 默认参数中不含这些位置，未填即使用默认战斗队伍。
    /// </summary>
    public IReadOnlyList<string> CombatSetupPaths { get; init; } = [];

    /// <summary>
    /// 与这台电脑有关、平时不需要改的顶层参数，只在节点的高级设置中显示。
    /// 默认参数中不含它们，没有单独设置时由任务在执行时读取独立任务页的当前配置。
    /// </summary>
    public IReadOnlyList<string> AdvancedParameters { get; init; } = [];

    /// <summary>
    /// 读取 <see cref="AdvancedParameters"/> 当前的全局配置值，高级设置据此显示没有单独设置的项；没有这类参数时为空。
    /// 只供编辑界面使用，不写入运行快照。
    /// </summary>
    [JsonIgnore]
    public Func<JObject>? ReadAdvancedDefaults { get; init; }

    /// <summary>
    /// 是否是由独立任务注册表提供的能力；添加菜单把它们收拢到“独立任务”子菜单。
    /// </summary>
    public bool IsSoloTask { get; init; }

    /// <summary>
    /// 菜单分组名，同组能力之间不插分隔线。
    /// </summary>
    public string Group { get; init; } = string.Empty;

    /// <summary>
    /// 菜单排序，数值小的在前。
    /// </summary>
    public int Order { get; init; }

    /// <summary>
    /// 新建一条龙配置时的默认顺序；0 表示不默认加入。
    /// </summary>
    public int OneDragonOrder { get; init; }
}
