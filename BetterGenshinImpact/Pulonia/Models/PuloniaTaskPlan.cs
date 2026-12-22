using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 一份任务计划的元信息、任务树和入口配置。
/// </summary>
public sealed class PuloniaTaskPlan
{
    /// <summary>
    /// 当前支持的文件格式版本。
    /// </summary>
    /// <remarks>
    /// 版本 3 以共享设置（settings、profile_id）取代预设和分组公共参数；
    /// 版本 4 以单值运行账户设置 <c>account_id</c> 取代账号绑定列表 <c>accounts</c>，并删除触发器的 <c>account_id</c>；
    /// 版本 5 删除资源版本字段（<c>resource_version</c>、<c>source.version</c>、<c>resource.approved_revision</c>），任务总是使用本机仓库的当前内容；
    /// 版本 6 增加计划默认战斗队伍 <c>combat_team_id</c>，秘境、首领、幽境危战和地脉花的队伍、策略与战斗配置字段合并为 <c>combat</c>。
    /// 开发期不转换也不读取旧版本，旧计划文件需要删除后重建。
    /// </remarks>
    public const int CurrentSchemaVersion = 6;

    /// <summary>
    /// 稳定计划 ID，同时作为存储文件名。
    /// </summary>
    [JsonProperty("id", Required = Required.Always)]
    public string Id { get; set; } = PuloniaId.NewPlanId();

    /// <summary>
    /// 文件格式版本，未知版本不能自动降级读取。
    /// </summary>
    [JsonProperty("schema_version", Required = Required.Always)]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>
    /// 内容修订号；新计划为 0，成功保存后递增。
    /// </summary>
    [JsonProperty("revision", Required = Required.Always)]
    public long Revision { get; set; }

    /// <summary>
    /// 计划显示名称，修改时不改变 ID。
    /// </summary>
    [JsonProperty("name", Required = Required.Always)]
    public string Name { get; set; } = "新计划";

    /// <summary>
    /// 用户填写的计划说明。
    /// </summary>
    [JsonProperty("description")]
    public string? Description { get; set; }

    /// <summary>
    /// 计划用途标记，用于界面归属分组和选择通知事件，不影响任务执行；旧文件缺省时按普通计划读取。
    /// </summary>
    [JsonProperty("purpose", Required = Required.DisallowNull)]
    public PuloniaTaskPlanPurpose Purpose { get; set; } = PuloniaTaskPlanPurpose.General;

    /// <summary>
    /// 唯一根节点，类型固定为 group。
    /// </summary>
    [JsonProperty("root_task", Required = Required.Always)]
    public PuloniaTask RootTask { get; set; } = new() { Name = "根分组" };

    /// <summary>
    /// 计划内定时与热键配置，运行状态和调度游标不写入此处。
    /// </summary>
    [JsonProperty("triggers", Required = Required.DisallowNull)]
    public List<PuloniaTaskTrigger> Triggers { get; set; } = [];

    /// <summary>
    /// 运行账户设置：为空（默认）表示为游戏里登录的账户执行，不切换；<c>acc_…</c> 表示指定账户，必要时先切换到该账户。
    /// 普通计划和一条龙都支持；只能指定填写了 UID 的账户，由运行准备检查。
    /// </summary>
    [JsonProperty("account_id")]
    public string? AccountId { get; set; }

    /// <summary>
    /// 计划默认战斗队伍 <c>cbt_…</c>，计划内没有自己选择队伍的战斗任务都使用它。
    /// 为空时依次使用引用本计划的外层计划的默认队伍和全局默认队伍；队伍是否存在由运行准备检查。
    /// </summary>
    [JsonProperty("combat_team_id")]
    public string? CombatTeamId { get; set; }

    /// <summary>
    /// “完成后”设置：通知、检查每日奖励和关闭操作。只对直接运行的计划生效，被引用时忽略。
    /// </summary>
    [JsonProperty("completion", Required = Required.DisallowNull)]
    public PuloniaPlanCompletion Completion { get; set; } = new();

    /// <summary>没有设置“完成后”时不写出，已有计划文件的内容不变。</summary>
    public bool ShouldSerializeCompletion() => Completion != new PuloniaPlanCompletion();
}
