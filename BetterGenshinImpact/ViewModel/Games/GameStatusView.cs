using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.Service.I18n;
using Wpf.Ui.Controls;

namespace BetterGenshinImpact.ViewModel.Games;

/// <summary>
/// 状态的轻重，决定圆点或图标的颜色。
/// </summary>
public enum GameStatusLevel
{
    /// <summary>没有打开。</summary>
    Neutral,

    /// <summary>正在进行，稍后会自己变化。</summary>
    Progress,

    /// <summary>正常工作。</summary>
    Good,

    /// <summary>需要用户处理。</summary>
    Attention
}

/// <summary>
/// 一个账号的游戏状态在界面上的样子：文字和可以点的按钮。启动页和账号切换器使用同一份，
/// 见 Docs/design/account-first.md 第 7 节。
/// </summary>
/// <param name="Level">轻重</param>
/// <param name="Title">状态，例如“正在做 每日一条龙”</param>
/// <param name="Detail">补充说明，例如“自动秘境 · 5/9”；没有时为空</param>
/// <param name="Actions">可以点的按钮，最该点的在最前</param>
public sealed record GameStatusView(GameStatusLevel Level, string Title, string Detail, IReadOnlyList<GameActionItem> Actions)
{
    /// <summary>正在做的任务已经用了多久；没有任务时为空。</summary>
    public string ElapsedText { get; init; } = "";

    /// <summary>标题之外的内容合成一行，例如“自动秘境 · 5/9 · 已用 12 分钟”；没有时为空。</summary>
    public string Summary => string.Join(" · ", new[] { Detail, ElapsedText }.Where(text => text.Length > 0));

    /// <summary>计划的进度，0 到 1；不知道时为 null。</summary>
    public double? Progress { get; init; }

    /// <summary>是否在等待打开、关闭或重新连接，没有进度可以显示。</summary>
    public bool IsWaiting => Level == GameStatusLevel.Progress && ElapsedText.Length == 0;

    /// <summary>最该点的按钮；正在关闭等不能操作的时候为 null。</summary>
    public GameActionItem? PrimaryAction => Actions.Count > 0 ? Actions[0] : null;

    /// <summary>是否需要用户处理。</summary>
    public bool NeedsAttention => Level == GameStatusLevel.Attention;

    /// <summary>
    /// 生成界面内容。
    /// </summary>
    /// <param name="game">账号的游戏；没有打开时为 null</param>
    /// <param name="place">账号选择的“在哪里玩”，没有打开时用于说明</param>
    public static GameStatusView Create(AccountGame? game, GamePlace place)
    {
        if (game is null)
        {
            return CreateClosed(place, null);
        }

        if (game.IsClosing)
        {
            return new GameStatusView(GameStatusLevel.Progress, T("正在关闭"), "", []);
        }

        if (game.IsReconnecting)
        {
            return new GameStatusView(GameStatusLevel.Progress, T("正在重新连接"), T("游戏和任务可能仍在继续"), [Close]);
        }

        return game.State switch
        {
            GameState.Opening => new GameStatusView(GameStatusLevel.Progress, T("正在打开"), game.Place switch
            {
                GamePlace.Cloud => T("正在进入网页版云原神，可能需要排队"),
                GamePlace.Desktop => T("正在打开桌面分身和原神"),
                _ => T("正在等待进入游戏")
                // 网页版云原神的页面可能停在程序认不出来的提示上，要能打开窗口查看和处理，否则只能取消
            }, game.Place == GamePlace.Cloud ? [GetWindowAction(game), Cancel] : [Cancel]),
            GameState.NeedsLogin when game.Place == GamePlace.Desktop => new GameStatusView(GameStatusLevel.Attention,
                T("需要输入 Windows 密码"), T("登录桌面分身后会自动继续"),
                [new GameActionItem(GameActionKind.Login, T("去输入"), SymbolRegular.Key24, IsPrimary: true), Cancel]),
            GameState.NeedsLogin => new GameStatusView(GameStatusLevel.Attention, T("需要登录"), T("登录后会自动继续"),
                [new GameActionItem(GameActionKind.Login, T("去登录"), SymbolRegular.Person24, IsPrimary: true), Cancel]),
            GameState.Ready => new GameStatusView(GameStatusLevel.Good, T("已进入游戏"), T("实时触发正在工作"),
                game.Place == GamePlace.Local ? [Detach, Close] : [GetWindowAction(game), Close]),
            GameState.Busy => CreateBusy(game),
            GameState.Lost => CreateLost(game),
            _ => CreateClosed(place, game.Report.Error)
        };
    }

    /// <summary>不再操作本机的游戏。</summary>
    private static GameActionItem Detach => new(GameActionKind.Detach, T("停止"), SymbolRegular.Stop24, IsPrimary: true, T("不再操作游戏，原神保持打开"));

    /// <summary>取消打开。</summary>
    private static GameActionItem Cancel => new(GameActionKind.CancelOpen, T("取消"), SymbolRegular.Dismiss24);

    /// <summary>关闭游戏。</summary>
    private static GameActionItem Close => new(GameActionKind.Close, T("关闭游戏"), SymbolRegular.Power24);

    /// <summary>没有打开，或打开失败。</summary>
    private static GameStatusView CreateClosed(GamePlace place, string? error)
    {
        IReadOnlyList<GameActionItem> actions =
            [new(GameActionKind.Open, T("启动"), SymbolRegular.Play24, IsPrimary: true)];
        return error is not null
            ? new GameStatusView(GameStatusLevel.Attention, T("没有打开成功"), error, actions)
            : new GameStatusView(GameStatusLevel.Neutral, T("原神没有打开"), place switch
            {
                GamePlace.Cloud => T("点“启动”会打开网页版云原神窗口，第一次需要登录"),
                GamePlace.Desktop => T("点“启动”会在桌面分身里打开原神，不占用鼠标键盘"),
                _ => T("点“启动”会打开原神，进入游戏后就能使用各项功能")
            }, actions);
    }

    /// <summary>正在做任务。</summary>
    private static GameStatusView CreateBusy(AccountGame game)
    {
        var activity = game.Report.Activity!;
        var stop = new GameActionItem(GameActionKind.StopActivity, T("停止"), SymbolRegular.Stop24, IsPrimary: true);
        if (activity.LoginRequest is { } request)
        {
            return new GameStatusView(GameStatusLevel.Attention, string.Format(T("{0} 在等你登录"), activity.Name ?? T("任务")), request,
                game.Place == GamePlace.Local ? [stop, Close]
                    : [new GameActionItem(GameActionKind.Login, T("去登录"), SymbolRegular.Person24, IsPrimary: true), stop with { IsPrimary = false }, Close]);
        }

        var elapsed = DateTimeOffset.Now - activity.StartedAt;
        return new GameStatusView(activity.IsPaused ? GameStatusLevel.Progress : GameStatusLevel.Good,
            string.Format(activity.IsPaused ? T("已暂停 {0}") : T("正在做 {0}"), activity.Name ?? T("任务")), DescribeProgress(activity),
            game.Place == GamePlace.Local ? [stop, Close] : [stop, GetWindowAction(game), Close])
        {
            ElapsedText = elapsed.TotalMinutes < 1
                ? T("刚刚开始")
                : elapsed.TotalHours < 1
                    ? string.Format(T("已用 {0} 分钟"), (int)elapsed.TotalMinutes)
                    : string.Format(T("已用 {0} 小时 {1} 分钟"), (int)elapsed.TotalHours, elapsed.Minutes),
            // 正在做第几个，做完的是前面那些
            Progress = activity.Total > 0 ? Math.Clamp((activity.Index - 1d) / activity.Total, 0, 1) : null
        };
    }

    /// <summary>连接断开了。</summary>
    private static GameStatusView CreateLost(AccountGame game)
    {
        var close = new GameActionItem(GameActionKind.Close, T("关闭"), SymbolRegular.Dismiss24);
        return game.Report.Interrupted is { } activity
            ? new GameStatusView(GameStatusLevel.Attention, T("连接断开了"),
                activity.Total > 0
                    ? string.Format(T("{0}做到 {1}/{2}"), activity.Name, activity.Index, activity.Total)
                    : string.Format(T("{0}没有做完"), activity.Name),
                [new GameActionItem(GameActionKind.Reconnect, T("重新连接并继续"), SymbolRegular.ArrowClockwise24, IsPrimary: true), close])
            : new GameStatusView(GameStatusLevel.Attention, T("连接断开了"), "",
                [new GameActionItem(GameActionKind.Reconnect, T("重新连接"), SymbolRegular.ArrowClockwise24, IsPrimary: true), close]);
    }

    /// <summary>当前任务和进度，例如“自动秘境 · 5/9”。</summary>
    private static string DescribeProgress(GameActivity activity)
    {
        var count = activity is { Total: > 1, Index: > 0 } ? $"{activity.Index}/{activity.Total}" : "";
        return activity.TaskName is { Length: > 0 } name
            ? count.Length > 0 ? $"{name} · {count}" : name
            : count;
    }

    /// <summary>显示或收起画面，取决于窗口现在是否显示着。</summary>
    private static GameActionItem GetWindowAction(AccountGame game) => game.Report.IsWindowVisible
        ? new GameActionItem(GameActionKind.Hide, T("收起画面"), SymbolRegular.EyeOff24, Description: T("任务照常进行"))
        : new GameActionItem(GameActionKind.Show, T("显示画面"), SymbolRegular.Eye24);

    /// <summary>翻译界面文字。</summary>
    private static string T(string text) => I18nService.Instance.Translate(text);
}
