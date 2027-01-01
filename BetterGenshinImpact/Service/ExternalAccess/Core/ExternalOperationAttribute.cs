using System;

namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>对外操作的权限，按功能划分。每个操作只属于一类，令牌可以有多类；同一功能的查看和修改在同一类中。</summary>
[Flags]
public enum ExternalPermission
{
    /// <summary>不对外提供，只在软件内部使用，例如 AI 助手自己的源码和日志工具；没有 HTTP 地址和 MCP 工具。</summary>
    None = 0,

    /// <summary>基本信息：软件和账号的状态、物品数量、运行结果。任何令牌都有。</summary>
    Basic = 1,

    /// <summary>运行任务：让软件自动去做的事，包括快速运行、脚本、独立任务、计划和自动演奏，以及停止和暂停。</summary>
    Tasks = 2,

    /// <summary>操作游戏：打开和关闭游戏、截图和识别画面、键鼠、按键宏。</summary>
    Game = 4,

    /// <summary>编辑计划：计划的内容，以及定时和快捷键触发器。</summary>
    Plans = 8,

    /// <summary>修改账号设置：各项设置、在哪里玩、实时触发功能的开关、战斗队伍和路线完成记录。</summary>
    Settings = 16,

    /// <summary>管理软件：日志、插件、脚本仓库、通知、下载、存储和检查更新。</summary>
    Software = 32,

    /// <summary>退出软件。</summary>
    Shutdown = 64,

    /// <summary>全部权限。</summary>
    All = Basic | Tasks | Game | Plans | Settings | Software | Shutdown
}

/// <summary>操作的影响，用于决定执行前要不要确认，与权限无关。</summary>
public enum ExternalEffect
{
    /// <summary>只查看，不改变任何内容。</summary>
    Read,

    /// <summary>开始、停止或开关一项功能，影响可以随时撤回。</summary>
    Control,

    /// <summary>修改或删除保存的内容，或者影响难以撤回，例如操作键鼠和退出软件。</summary>
    Manage
}

/// <summary>
/// 把一个方法声明为对外操作。方法最多接收一个请求对象、一个 <see cref="ExternalAccount"/> 和一个取消令牌，不涉及具体的传输方式。
/// </summary>
/// <param name="id">操作 ID，例如 <c>runs.start</c>。</param>
/// <param name="effect">操作的影响。</param>
/// <param name="description">面向调用方的说明，同时用作 MCP 工具说明。</param>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ExternalOperationAttribute(string id, ExternalEffect effect, string description) : Attribute
{
    /// <summary>操作 ID。</summary>
    public string Id { get; } = id;

    /// <summary>操作的影响。</summary>
    public ExternalEffect Effect { get; } = effect;

    /// <summary>面向调用方的说明。</summary>
    public string Description { get; } = description;

    /// <summary>需要的权限；写明后才有 HTTP 地址和 MCP 工具，默认只在软件内部使用。</summary>
    public ExternalPermission Permission { get; init; }

    /// <summary>是否只是开始一项后台工作，返回时工作尚未完成。</summary>
    public bool StartsBackgroundWork { get; init; }

    /// <summary>
    /// 是否操作游戏或读取它的画面和任务，要在账号的游戏所在的进程中执行。游戏没有打开时返回错误，不自动打开。
    /// </summary>
    public bool RunsInGame { get; init; }

    /// <summary>是否开始一个任务：游戏没有打开时先打开，等到能够操作后再执行。只与 <see cref="RunsInGame"/> 一起使用。</summary>
    public bool OpensGame { get; init; }
}

/// <summary>标记一个包含对外操作的类，供注册表收集。</summary>
public interface IExternalOperations;
