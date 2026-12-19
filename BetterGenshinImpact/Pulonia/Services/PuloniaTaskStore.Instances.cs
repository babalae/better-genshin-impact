using System.IO;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 实例目录 <c>instances/&lt;实例目录名&gt;</c> 的路径规则。目录中只有该实例写入的运行状态 <c>state.json</c> 和在线标记，
/// 不保存设置：实例不记录账户，运行账户在运行开始时由游戏里的 UID 决定。
/// </summary>
public sealed partial class PuloniaTaskStore
{
    /// <summary>实例目录的父目录名，相对于 User/Pulonia。</summary>
    private const string InstancesDirectoryName = "instances";
    /// <summary>实例运行状态文件名。</summary>
    internal const string StateFileName = "state.json";

    /// <summary>
    /// 实例运行状态文件路径 <c>instances/&lt;实例目录名&gt;/state.json</c>，备份为同目录的 <c>state.json.bak</c>。
    /// 实例键先经格式校验再参与路径计算。
    /// </summary>
    /// <param name="instanceKey">实例键</param>
    /// <returns>完整路径</returns>
    internal string GetStatePath(string instanceKey)
        => Path.Combine(GetInstanceDirectory(instanceKey), StateFileName);

    /// <summary>实例目录 <c>instances/&lt;实例目录名&gt;</c>；实例键先经格式校验再参与路径计算。</summary>
    /// <param name="instanceKey">实例键</param>
    private string GetInstanceDirectory(string instanceKey)
        => Path.Combine(RootDirectory, InstancesDirectoryName, PuloniaInstanceKey.ToDirectoryName(instanceKey));
}
