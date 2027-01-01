namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 账号在哪里玩。每个账号各选一处，见 Docs/design/account-first.md 第 1 节。
/// </summary>
public enum GamePlace
{
    /// <summary>本机的原神（包括 Windows 版云原神），由主程序直接操作，会占用鼠标键盘。</summary>
    Local,

    /// <summary>桌面分身里的原神，不占用鼠标键盘；整台电脑只有一个桌面分身。</summary>
    Desktop,

    /// <summary>网页版云原神，不用安装游戏；每个账号各开各的。</summary>
    Cloud
}
