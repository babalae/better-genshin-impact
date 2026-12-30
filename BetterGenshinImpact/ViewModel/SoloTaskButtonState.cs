using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel;

/// <summary>
/// 一个独立任务按钮的只读展示状态。
/// </summary>
/// <param name="taskId">此按钮负责的独立任务标识</param>
public sealed partial class SoloTaskButtonState(string taskId) : ObservableObject
{
    /// <summary>
    /// 此按钮负责的独立任务标识。
    /// </summary>
    public string TaskId { get; } = taskId;

    /// <summary>
    /// 界面选择的账号是否正在做这个任务。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ButtonText))]
    [NotifyPropertyChangedFor(nameof(CanInteract))]
    private bool _isRunning;

    /// <summary>
    /// 从本页发出的启动或停止请求还没有完成。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ButtonText))]
    [NotifyPropertyChangedFor(nameof(CanInteract))]
    private bool _isPending;

    /// <summary>
    /// 不能启动的原因，例如“正在做 每日一条龙”；可以启动时为 null。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInteract))]
    private string? _blockedReason;

    /// <summary>
    /// 按钮文字。
    /// </summary>
    public string ButtonText => (IsPending, IsRunning) switch
    {
        (true, true) => "停止中",
        (true, false) => "启动中",
        (false, true) => "停止",
        _ => "启动"
    };

    /// <summary>
    /// 当前是否可以点击。
    /// </summary>
    public bool CanInteract => !IsPending && (IsRunning || BlockedReason is null);
}
