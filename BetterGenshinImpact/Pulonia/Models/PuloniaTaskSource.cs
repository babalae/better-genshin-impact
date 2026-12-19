using Newtonsoft.Json;
using BetterGenshinImpact.Core.Script.Repositories;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 计划引用或目录引用的定位信息。
/// </summary>
public sealed class PuloniaTaskSource
{
    /// <summary>
    /// 来源类型：plan 或 directory。
    /// </summary>
    [JsonProperty("kind", Required = Required.Always)]
    public string Kind { get; set; } = "directory";

    /// <summary>
    /// 计划引用目标 ID。
    /// </summary>
    [JsonProperty("plan_id")]
    public string? PlanId { get; set; }

    /// <summary>
    /// 本地目录位置；相对路径以程序目录为基准。
    /// </summary>
    [JsonProperty("path")]
    public string? Path { get; set; }

    /// <summary>目录引用的仓库定位，文件清单在每次运行准备时按本机仓库的当前内容展开。</summary>
    [JsonProperty("resource", NullValueHandling = NullValueHandling.Ignore)]
    public ScriptResourceReference? Resource { get; set; }

    /// <summary>
    /// 目录中的资源类型；原型支持 pathing 和 keymouse JSON 文件。
    /// </summary>
    [JsonProperty("task_type")]
    public string? TaskType { get; set; }

    /// <summary>
    /// 是否包含子目录；始终跳过重解析点。
    /// </summary>
    [JsonProperty("recursive")]
    public bool Recursive { get; set; } = true;
}
