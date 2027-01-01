using Wpf.Ui.Controls;

namespace BetterGenshinImpact.ViewModel.Games;

/// <summary>
/// 用户对一个账号的游戏能做的操作。
/// </summary>
public enum GameActionKind
{
    /// <summary>打开游戏。</summary>
    Open,

    /// <summary>取消正在进行的打开。</summary>
    CancelOpen,

    /// <summary>显示网页版云原神窗口，让用户登录。</summary>
    Login,

    /// <summary>停止正在做的任务。</summary>
    StopActivity,

    /// <summary>不再操作本机的游戏，游戏保持打开。</summary>
    Detach,

    /// <summary>显示游戏画面。</summary>
    Show,

    /// <summary>收起游戏画面，任务照常进行。</summary>
    Hide,

    /// <summary>关闭游戏。</summary>
    Close,

    /// <summary>重新打开断开的游戏，并继续断开时的计划。</summary>
    Reconnect
}

/// <summary>
/// 一个操作按钮。
/// </summary>
/// <param name="Kind">操作</param>
/// <param name="Text">按钮文字</param>
/// <param name="Icon">按钮图标</param>
/// <param name="IsPrimary">是否为这个状态下最该点的按钮，每个状态只有一个</param>
/// <param name="Description">鼠标停留时的说明；文字已经足够清楚时为 null</param>
public sealed record GameActionItem(GameActionKind Kind, string Text, SymbolRegular Icon, bool IsPrimary = false, string? Description = null);
