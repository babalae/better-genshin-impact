using BetterGenshinImpact.Service.ExternalAccess.Core;
using System.Collections.Generic;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>助手的模式：哪些操作直接执行，哪些先问用户。取值写入配置文件，不能调整顺序。</summary>
public enum AgentPermissionMode
{
    /// <summary>逐项确认：只有查看和停止直接执行。</summary>
    Confirm,

    /// <summary>自动：直接执行，删除、退出和不能撤销的修改仍先问；用户可以在设置中增加要问的类别。</summary>
    Auto,

    /// <summary>完全放行：全部直接执行，只对当前对话有效。</summary>
    Unrestricted
}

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

    /// <summary>删除内容、关闭游戏和退出软件，除完全放行外始终要确认。</summary>
    Destructive,

    /// <summary>操作键鼠、把游戏切到前台。会占用用户的键鼠，能做的事也不限于软件已有的功能，所以与启动任务分开。</summary>
    Input
}

/// <summary>
/// 判断助手的操作是直接执行还是先问用户。只依据操作本身、当前模式和用户的设置，不参考模型给出的说明。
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

    /// <summary>
    /// 自动模式下可以直接执行的修改：能够撤销，或只新建内容、不影响已有的。
    /// 没有列出的每次都问，例如启用插件会运行第三方代码；以后新增的修改类操作默认也要问。
    /// </summary>
    private static readonly HashSet<string> DirectChanges = [.. AgentChangeUndo.SupportedOperations, "plans.create", "keyMacros.create"];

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

    /// <summary>这类操作是否在任何模式下都直接执行。</summary>
    /// <param name="category">操作类别。</param>
    public static bool IsAlwaysDirect(AgentOperationCategory category) => category is AgentOperationCategory.View or AgentOperationCategory.Halt;

    /// <summary>取得操作在指定模式下的确认方式。</summary>
    /// <param name="operationId">操作 ID。</param>
    /// <param name="category">操作类别。</param>
    /// <param name="mode">模式。</param>
    /// <param name="config">助手设置，只影响自动模式。</param>
    public static AgentApprovalMode GetApproval(string operationId, AgentOperationCategory category, AgentPermissionMode mode, AgentConfig config)
    {
        // 1. 不受设置影响的情况
        if (IsAlwaysDirect(category) || mode == AgentPermissionMode.Unrestricted)
        {
            return AgentApprovalMode.Direct;
        }

        if (category == AgentOperationCategory.Destructive)
        {
            return AgentApprovalMode.Always;
        }

        // 2. 逐项确认：修改每次都问，其他类别允许一次后本次对话不再问
        if (mode == AgentPermissionMode.Confirm)
        {
            return category == AgentOperationCategory.Change ? AgentApprovalMode.Always : AgentApprovalMode.OncePerConversation;
        }

        // 3. 自动：按用户的设置
        return category switch
        {
            AgentOperationCategory.Screen => config.AutoScreenApproval,
            AgentOperationCategory.Input => config.AutoInputApproval,
            AgentOperationCategory.Control => config.AutoControlApproval,
            AgentOperationCategory.Change when DirectChanges.Contains(operationId) => config.AutoChangeApproval,
            _ => AgentApprovalMode.Always
        };
    }

    /// <summary>这次执行前是否要问用户。</summary>
    /// <param name="operationId">操作 ID。</param>
    /// <param name="category">操作类别。</param>
    /// <param name="mode">模式。</param>
    /// <param name="config">助手设置。</param>
    /// <param name="granted">本次对话中已经允许过的类别。</param>
    public static bool RequiresApproval(string operationId, AgentOperationCategory category, AgentPermissionMode mode, AgentConfig config,
        IReadOnlySet<AgentOperationCategory> granted) => GetApproval(operationId, category, mode, config) switch
        {
            AgentApprovalMode.Direct => false,
            AgentApprovalMode.OncePerConversation => !granted.Contains(category),
            _ => true
        };
}
