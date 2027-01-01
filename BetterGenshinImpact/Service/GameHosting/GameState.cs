namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 一个账号的游戏的六种状态，启动页、账号切换器、通知和接口都使用它们，见 Docs/design/account-first.md 第 7 节。
/// </summary>
public enum GameState
{
    /// <summary>没有打开。</summary>
    Closed,

    /// <summary>正在打开，包括网页版云原神排队。</summary>
    Opening,

    /// <summary>需要登录，登录后自动继续。</summary>
    NeedsLogin,

    /// <summary>已进入游戏，没有在做任务。</summary>
    Ready,

    /// <summary>正在做任务。</summary>
    Busy,

    /// <summary>进入游戏后连接断开了。</summary>
    Lost
}
