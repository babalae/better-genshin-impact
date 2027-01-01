namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 一次运行为谁执行、由谁发起。由主程序的运行调度填写，随请求交给执行它的进程。
/// </summary>
public sealed record PuloniaRunContext
{
    /// <summary>预先生成的运行 ID；为空时由执行的进程生成。</summary>
    public string? RunId { get; init; }

    /// <summary>为哪个账号运行；为空时为当前账号。</summary>
    public string? AccountId { get; init; }

    /// <summary>用户正在操作：需要换账号而没有登录资料时，等用户在游戏里切换，不直接结束。</summary>
    public bool IsAttended { get; init; }
}
