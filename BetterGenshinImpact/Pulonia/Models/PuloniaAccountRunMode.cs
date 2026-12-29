namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 为多个账号运行同一个计划时的先后关系，见 Docs/design/account-first.md 第 3.5 节。
/// </summary>
public enum PuloniaAccountRunMode
{
    /// <summary>同时运行：不同地方的账号一起开始，同一个地方仍然依次运行。</summary>
    Parallel,

    /// <summary>依次运行：不论在哪里，一次只运行一个账号，按选择的顺序进行。</summary>
    Sequential
}
