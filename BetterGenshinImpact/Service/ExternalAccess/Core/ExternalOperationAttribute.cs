using System;

namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>使用对外操作需要的权限。每个操作只需要一项，令牌可以有多项。</summary>
[Flags]
public enum ExternalPermission
{
    /// <summary>查看状态、列表、日志和画面。</summary>
    Read = 1,

    /// <summary>开始和停止任务、打开和关闭游戏、开关功能。</summary>
    Control = 2,

    /// <summary>修改或删除保存的数据。</summary>
    Manage = 4,

    /// <summary>直接操作键盘和鼠标。</summary>
    Input = 8,

    /// <summary>退出软件。</summary>
    Shutdown = 16,

    /// <summary>全部权限。</summary>
    All = Read | Control | Manage | Input | Shutdown
}

/// <summary>操作对谁开放。</summary>
public enum ExternalExposure
{
    /// <summary>只在软件内部使用，例如 AI 助手自己的源码和日志工具；没有 HTTP 地址和 MCP 工具。</summary>
    Internal,

    /// <summary>给网页版和 AI 助手使用：有 HTTP 地址，没有 MCP 工具。参数和返回内容跟着软件的内部结构变化，不承诺稳定。</summary>
    FirstParty,

    /// <summary>给任何外部程序使用：有 HTTP 地址和 MCP 工具，发布后保持兼容。</summary>
    Public
}

/// <summary>
/// 把一个方法声明为对外操作。方法最多接收一个请求对象、一个 <see cref="ExternalAccount"/> 和一个取消令牌，不涉及具体的传输方式。
/// </summary>
/// <param name="id">操作 ID，例如 <c>runs.start</c>。</param>
/// <param name="permission">需要的权限。</param>
/// <param name="description">面向调用方的说明，同时用作 MCP 工具说明。</param>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ExternalOperationAttribute(string id, ExternalPermission permission, string description) : Attribute
{
    /// <summary>操作 ID。</summary>
    public string Id { get; } = id;

    /// <summary>需要的权限。</summary>
    public ExternalPermission Permission { get; } = permission;

    /// <summary>面向调用方的说明。</summary>
    public string Description { get; } = description;

    /// <summary>对谁开放；默认只在软件内部使用，需要时再开放。</summary>
    public ExternalExposure Exposure { get; init; }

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
