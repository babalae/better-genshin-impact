using BetterGenshinImpact.Service.Instance;
using System;

namespace BetterGenshinImpact.Service.ExternalAccess.Instances;

/// <summary>对外的实例状态。</summary>
public enum ExternalInstanceState
{
    /// <summary>没有运行。</summary>
    Stopped,

    /// <summary>已启动，接口还没有就绪。</summary>
    Starting,

    /// <summary>接口可用。</summary>
    Ready,

    /// <summary>没有可用的接口，需要用户处理或清理。</summary>
    Unavailable
}

/// <summary>对外的实例信息。</summary>
/// <param name="Id">实例 ID。</param>
/// <param name="Key">软件内部的实例键。</param>
/// <param name="Name">名称。</param>
/// <param name="Type">实例类型。</param>
/// <param name="State">状态。</param>
/// <param name="BaseUrl">接口地址，只在 <see cref="ExternalInstanceState.Ready"/> 时有值。</param>
/// <param name="Message">不可用的原因。</param>
public sealed record ExternalInstanceDto(string Id, string Key, string Name, BetterGiInstanceType Type,
    ExternalInstanceState State, string? BaseUrl, string? Message);

/// <summary>推导实例状态所需的全部事实。</summary>
/// <param name="IsRunning">实例进程或桌面分身会话是否存在。</param>
/// <param name="Report">实例上报的接口状态；没有连接或尚未上报时为 null。</param>
/// <param name="StartingSince">开始等待接口就绪的时间；不处于启动过程时为 null。</param>
/// <param name="Failure">启动失败的原因。</param>
public sealed record ExternalInstanceFacts(bool IsRunning, ExternalAccessReport? Report, DateTimeOffset? StartingSince, string? Failure)
{
    /// <summary>等待接口就绪的上限；桌面分身需要登录 Windows，明显慢于云原神实例。</summary>
    private static readonly TimeSpan StartingTimeout = TimeSpan.FromSeconds(120);

    /// <summary>按事实推导实例信息。</summary>
    /// <param name="identity">实例身份。</param>
    /// <param name="now">当前时间。</param>
    public ExternalInstanceDto Resolve(ExternalInstanceIdentity identity, DateTimeOffset now)
    {
        var (state, message) = this switch
        {
            { Report.Port: not null } => (ExternalInstanceState.Ready, null),
            { Report: not null } => (ExternalInstanceState.Unavailable, Report.Message),
            { Failure: not null } => (ExternalInstanceState.Unavailable, Failure),
            { IsRunning: false } => (ExternalInstanceState.Stopped, null),
            _ when StartingSince is { } since && now - since < StartingTimeout => (ExternalInstanceState.Starting, null),
            _ => (ExternalInstanceState.Unavailable, "实例仍在运行，但没有连接到主实例或没有提供接口。")
        };
        return new ExternalInstanceDto(identity.Id, identity.Key, identity.Name, identity.Type, state,
            Report?.Port is { } port ? identity.GetBaseUrl(port) : null, message);
    }
}
