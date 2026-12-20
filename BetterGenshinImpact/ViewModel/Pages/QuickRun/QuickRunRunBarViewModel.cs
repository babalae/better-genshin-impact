using BetterGenshinImpact.Pulonia.QuickRun;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>页面底部的运行条：只在有运行或刚结束时出现，结束后按结果给出下一步。内容变化时整体重建。</summary>
/// <param name="run">运行说明。</param>
/// <param name="queuedCount">后面还有几项排队。</param>
/// <param name="canRetry">条目是否还能再次运行。</param>
public sealed class QuickRunRunBarViewModel(QuickRunRunSummary run, int queuedCount, bool canRetry)
{
    /// <summary>运行说明。</summary>
    public QuickRunRunSummary Run { get; } = run;

    /// <summary>标题，例如“正在运行：幽光星星”。</summary>
    public string Title { get; } = run.State switch
    {
        QuickRunRunState.Queued => "排队中：",
        QuickRunRunState.Running => "正在运行：",
        QuickRunRunState.Stopping => "正在停止：",
        QuickRunRunState.Completed => "完成：",
        QuickRunRunState.TeamProblem => "队伍不对：",
        QuickRunRunState.Stopped => "已停止：",
        _ => "没有完成："
    } + run.Name;

    /// <summary>排队说明；没有排队时为空。</summary>
    public string QueueText { get; } = queuedCount > 0 ? $"后面还有 {queuedCount} 项排队" : string.Empty;

    /// <summary>颜色键：running、ready、caution、failed，其余为中性。</summary>
    public string StateKind { get; } = run.State switch
    {
        QuickRunRunState.Running or QuickRunRunState.Queued => "running",
        QuickRunRunState.Completed => "ready",
        QuickRunRunState.TeamProblem => "caution",
        QuickRunRunState.Failed => "failed",
        _ => string.Empty
    };

    /// <summary>是否可以停止。</summary>
    public bool CanStop { get; } = run.State is QuickRunRunState.Queued or QuickRunRunState.Running;

    /// <summary>是否已经结束，可以查看记录和关闭。</summary>
    public bool IsFinished { get; } = !run.IsActive;

    /// <summary>是否可以改队伍。</summary>
    public bool CanChangeTeam { get; } = canRetry && run.State == QuickRunRunState.TeamProblem;

    /// <summary>是否可以重新运行。</summary>
    public bool CanRerun { get; } = canRetry && run.State is QuickRunRunState.Failed or QuickRunRunState.Stopped;
}
