using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 主程序的运行调度状态，存在 <c>User/Pulonia/state.json</c>，只由主程序写入：定时处理到哪里，以及还没有做完的运行。
/// 各次运行的执行过程由执行它的进程记录，见 <see cref="PuloniaTaskState"/>。
/// </summary>
public sealed class PuloniaRunScheduleState
{
    /// <summary>当前支持的格式版本。</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>格式版本。</summary>
    [JsonProperty("schema_version", Required = Required.Always)]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>
    /// 已处理日程的定时触发游标，恢复、补触发和时钟回拨共用；快捷键不写游标。
    /// 每个现有定时触发器至多一条，计划或触发器删除后由触发检查剔除。
    /// </summary>
    [JsonProperty("triggers", Required = Required.DisallowNull)]
    public List<PuloniaTaskTriggerState> Triggers { get; set; } = [];

    /// <summary>还没有全部做完的运行，按提交顺序排列。</summary>
    [JsonProperty("groups", Required = Required.DisallowNull)]
    public List<PuloniaRunGroup> Groups { get; set; } = [];
}

/// <summary>
/// 一次“开始”或一次定时：同一个计划为一个或多个账号运行。
/// </summary>
public sealed class PuloniaRunGroup
{
    /// <summary>为哪些账号运行，按选择的顺序排列。</summary>
    [JsonProperty("runs", Required = Required.Always)]
    public List<PuloniaAccountRun> Runs { get; set; } = [];

    /// <summary>计划名称。</summary>
    [JsonProperty("plan_name", Required = Required.Always)]
    public string PlanName { get; set; } = "";

    /// <summary>不保存的计划的完整内容，用于快速运行；运行已保存的计划时为空。</summary>
    [JsonProperty("plan_json")]
    public string? PlanJson { get; set; }

    /// <summary>要运行什么，对全部账号相同。</summary>
    [JsonProperty("request", Required = Required.Always)]
    public PuloniaTaskRequest Request { get; set; } = new();

    /// <summary>多个账号的先后关系。</summary>
    [JsonProperty("mode")]
    public PuloniaAccountRunMode Mode { get; set; }

    /// <summary>是否由用户在界面上发起。</summary>
    [JsonProperty("is_attended")]
    public bool IsAttended { get; set; }

    /// <summary>用户是否正在等它开始：在界面上只为一个账号发起。为多个账号发起时，后面的账号可能很久才轮到。</summary>
    [JsonIgnore]
    public bool IsWatched => IsAttended && Runs.Count == 1;

    /// <summary>全部账号做完后的操作，提交时从计划中读取。</summary>
    [JsonProperty("completion_action")]
    public PuloniaCompletionAction CompletionAction { get; set; }

    /// <summary>提交时间。</summary>
    [JsonProperty("submitted_at", Required = Required.Always)]
    public DateTimeOffset SubmittedAt { get; set; }
}

/// <summary>
/// 一组运行中一个账号的运行。
/// </summary>
public sealed class PuloniaAccountRun
{
    /// <summary>运行 ID，提交时生成；执行、停止和执行记录都使用它。</summary>
    [JsonProperty("run_id", Required = Required.Always)]
    public string RunId { get; set; } = "";

    /// <summary>账号 ID。</summary>
    [JsonProperty("account_id", Required = Required.Always)]
    public string AccountId { get; set; } = "";

    /// <summary>已经交给哪里的进程执行；还没有交出时为空。</summary>
    [JsonProperty("place")]
    public GamePlace? Place { get; set; }

    /// <summary>游戏是为这些运行自动打开的，做完后要关闭；意外退出后重新启动时据此继续。</summary>
    [JsonProperty("closes_game")]
    public bool ClosesGame { get; set; }

    /// <summary>结束状态；还没有结束时为空。</summary>
    [JsonProperty("status")]
    public PuloniaTaskRunStatus? Status { get; set; }
}
