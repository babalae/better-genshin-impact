using BetterGenshinImpact.Service.ExternalAccess.Core;
using System.Collections.Generic;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>执行操作前的确认方式。取值写入配置文件，不能调整顺序。</summary>
public enum AgentApprovalMode
{
    /// <summary>直接执行。</summary>
    Direct,

    /// <summary>每个对话问一次，允许后同类操作不再询问。</summary>
    OncePerConversation,

    /// <summary>每次都问。</summary>
    Always
}

/// <summary>按影响大小划分的操作类别。</summary>
public enum AgentOperationCategory
{
    /// <summary>查看状态、设置、日志和源码。</summary>
    View,

    /// <summary>查看游戏画面，包括截图和识别文字。不影响游戏，但画面内容会发给模型，所以与其他查看分开。</summary>
    Screen,

    /// <summary>让正在进行的事情停下，始终直接执行，不让用户在想停下时还要确认。</summary>
    Halt,

    /// <summary>启动、停止任务和开关功能。</summary>
    Control,

    /// <summary>修改设置、计划和队伍等已保存的内容。</summary>
    Change,

    /// <summary>删除内容、关闭游戏和退出软件，始终要确认。</summary>
    Destructive,

    /// <summary>操作键鼠、把游戏切到前台。会占用用户的键鼠，能做的事也不限于软件已有的功能，所以与启动任务分开。</summary>
    Input
}

/// <summary>
/// 判断助手的操作是直接执行还是先问用户。只依据操作本身和用户的设置，不参考模型给出的说明。
/// </summary>
public static class AgentApprovalPolicy
{
    /// <summary>
    /// 不提供给助手的操作：健康检查只供程序使用；日志由 logs.read 代替，它能读到以前的日志；
    /// 暂不管理其他实例。
    /// </summary>
    private static readonly HashSet<string> ExcludedOperations =
    [
        "system.health", "logs.list",
        "instances.list", "instances.get", "instances.create", "instances.start", "instances.stop", "instances.delete"
    ];

    /// <summary>影响与声明的级别不同的操作。</summary>
    private static readonly Dictionary<string, AgentOperationCategory> SpecialCategories = new()
    {
        // 只生成任务内容，不保存也不执行
        ["plans.createTask"] = AgentOperationCategory.View,
        ["runtime.screenshot"] = AgentOperationCategory.Screen,
        ["screen.readText"] = AgentOperationCategory.Screen,
        ["screen.findImage"] = AgentOperationCategory.Screen,
        ["screen.getColor"] = AgentOperationCategory.Screen,
        ["screen.findColor"] = AgentOperationCategory.Screen,
        // 只留在内存中供找图使用，不发给模型
        ["screen.saveTemplate"] = AgentOperationCategory.View,
        ["runtime.activateWindow"] = AgentOperationCategory.Input,
        ["input.perform"] = AgentOperationCategory.Input,
        ["activity.stop"] = AgentOperationCategory.Halt,
        ["activity.pause"] = AgentOperationCategory.Halt,
        ["accounts.clearRouteCompletions"] = AgentOperationCategory.Destructive,
        ["keyMacros.delete"] = AgentOperationCategory.Destructive,
        ["plans.delete"] = AgentOperationCategory.Destructive,
        ["profiles.delete"] = AgentOperationCategory.Destructive,
        ["storage.cleanup"] = AgentOperationCategory.Destructive,
        ["runtime.closeGame"] = AgentOperationCategory.Destructive,
        ["system.shutdown"] = AgentOperationCategory.Destructive
    };

    /// <summary>助手能否使用这个操作。</summary>
    /// <param name="operationId">操作 ID。</param>
    public static bool IsOffered(string operationId) => !ExcludedOperations.Contains(operationId);

    /// <summary>取得操作的类别。</summary>
    /// <param name="operationId">操作 ID。</param>
    /// <param name="level">操作声明的级别。</param>
    public static AgentOperationCategory GetCategory(string operationId, ExternalAccessLevel level)
        => SpecialCategories.TryGetValue(operationId, out var category) ? category : level switch
        {
            ExternalAccessLevel.Read => AgentOperationCategory.View,
            ExternalAccessLevel.Control => AgentOperationCategory.Control,
            _ => AgentOperationCategory.Change
        };

    /// <summary>取得类别当前的确认方式。</summary>
    /// <param name="category">操作类别。</param>
    /// <param name="config">助手设置。</param>
    public static AgentApprovalMode GetMode(AgentOperationCategory category, AgentConfig config) => category switch
    {
        AgentOperationCategory.View => config.ViewApproval,
        AgentOperationCategory.Screen => config.ScreenApproval,
        AgentOperationCategory.Halt => AgentApprovalMode.Direct,
        AgentOperationCategory.Control => config.ControlApproval,
        AgentOperationCategory.Change => config.ChangeApproval,
        AgentOperationCategory.Input => config.InputApproval,
        // 不受设置影响
        _ => AgentApprovalMode.Always
    };

    /// <summary>这次执行前是否要问用户。</summary>
    /// <param name="category">操作类别。</param>
    /// <param name="config">助手设置。</param>
    /// <param name="granted">本次对话中已经允许过的类别。</param>
    public static bool RequiresApproval(AgentOperationCategory category, AgentConfig config, IReadOnlySet<AgentOperationCategory> granted)
        => GetMode(category, config) switch
        {
            AgentApprovalMode.Direct => false,
            AgentApprovalMode.OncePerConversation => !granted.Contains(category),
            _ => true
        };
}
