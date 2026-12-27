using System;

namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>对外操作的权限级别。</summary>
public enum ExternalAccessLevel
{
    /// <summary>只读。</summary>
    Read,

    /// <summary>启动、停止、开关。</summary>
    Control,

    /// <summary>修改或删除保存的数据。</summary>
    Manage
}

/// <summary>提供对外操作的实例范围。</summary>
public enum ExternalInstanceScope
{
    /// <summary>每个实例都提供。</summary>
    All,

    /// <summary>只有主实例提供。</summary>
    PrimaryOnly
}

/// <summary>
/// 把一个方法声明为对外操作。方法最多接收一个请求对象和一个取消令牌，不涉及具体的传输方式。
/// </summary>
/// <param name="id">操作 ID，例如 <c>runs.start</c>。</param>
/// <param name="level">权限级别。</param>
/// <param name="description">面向调用方的说明，同时用作 MCP 工具说明。</param>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ExternalOperationAttribute(string id, ExternalAccessLevel level, string description) : Attribute
{
    /// <summary>操作 ID。</summary>
    public string Id { get; } = id;

    /// <summary>权限级别。</summary>
    public ExternalAccessLevel Level { get; } = level;

    /// <summary>面向调用方的说明。</summary>
    public string Description { get; } = description;

    /// <summary>提供该操作的实例范围。</summary>
    public ExternalInstanceScope Scope { get; init; } = ExternalInstanceScope.All;

    /// <summary>是否只是开始一项后台工作，返回时工作尚未完成。</summary>
    public bool StartsBackgroundWork { get; init; }
}

/// <summary>标记一个包含对外操作的类，供注册表收集。</summary>
public interface IExternalOperations;
