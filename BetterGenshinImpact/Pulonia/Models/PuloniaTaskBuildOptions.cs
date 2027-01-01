using System.Collections.Generic;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 本次运行准备的显式输入，不从全局业务配置读取参数。
/// </summary>
public sealed class PuloniaTaskBuildOptions
{
    /// <summary>可选编辑树运行范围，裁剪只作用于准备副本并保留祖先配置。</summary>
    public string? TargetTaskId { get; set; }
    /// <summary>
    /// 可用类型和资源说明；未注册类型在准备阶段报错。
    /// </summary>
    public List<PuloniaTaskDefinition> Definitions { get; init; } = [];

    /// <summary>
    /// 资源基础目录，用于解析相对路径。
    /// </summary>
    public string BaseDirectory { get; init; } = System.AppContext.BaseDirectory;

    /// <summary>为哪个账号准备；为空时按计划指定的账号，其次当前账号。</summary>
    public string? AccountId { get; set; }

    /// <summary>
    /// 最大展开深度，同时约束计划引用与任务树。
    /// </summary>
    public int MaxDepth { get; init; } = 64;

    /// <summary>
    /// 最大展开节点数，防止目录与分组多轮展开无界占用内存。
    /// </summary>
    public int MaxNodes { get; init; } = 10000;
}
