using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.Service.Agent.Model;

/// <summary>运行卡片的状态。</summary>
public enum AgentRunState
{
    /// <summary>排队或准备中。</summary>
    Waiting,

    /// <summary>运行中。</summary>
    Running,

    /// <summary>停止中。</summary>
    Stopping,

    /// <summary>已完成。</summary>
    Completed,

    /// <summary>失败，或中断后需要用户处理。</summary>
    Failed,

    /// <summary>已停止。</summary>
    Stopped,

    /// <summary>查不到这次运行，不知道结果。</summary>
    Unknown
}

/// <summary>助手启动的一次运行，由程序更新进度，不经过模型，见 <see cref="AgentRunTracker"/>。</summary>
public sealed partial class AgentRun : AgentAccountItem
{
    /// <summary>运行 ID。</summary>
    public required string RunId { get; init; }

    /// <summary>是否为独立任务，否则为计划运行。</summary>
    public bool IsSolo { get; init; }

    /// <summary>卡片出现的时间，更早的日志与这次运行无关。</summary>
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>计划或任务的名称。</summary>
    [ObservableProperty]
    private string _title = string.Empty;

    /// <summary>账号名称；只有一个账号时为 null。</summary>
    [ObservableProperty]
    private string? _accountName;

    /// <summary>状态。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    private AgentRunState _state;

    /// <summary>运行时为正在执行的任务，结束后为原因；没有时为空。</summary>
    [ObservableProperty]
    private string _detail = string.Empty;

    /// <summary>运行期间最新的一条日志；没有时为 null。</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private string? _log;

    /// <summary>是否还没有结束。</summary>
    [JsonIgnore]
    public bool IsActive => State is AgentRunState.Waiting or AgentRunState.Running or AgentRunState.Stopping;
}
