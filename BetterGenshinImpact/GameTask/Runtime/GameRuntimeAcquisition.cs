namespace BetterGenshinImpact.GameTask.Runtime;

/// <summary>
/// 获取运行环境的结果
/// </summary>
/// <param name="Runtime">获取到的运行环境；没有获取到时为 null</param>
/// <param name="FailureReason">没有获取到的原因，可以直接展示给用户</param>
public sealed record GameRuntimeAcquisition(GameRuntime? Runtime, string? FailureReason)
{
    /// <summary>
    /// 获取成功
    /// </summary>
    public static GameRuntimeAcquisition Success(GameRuntime runtime) => new(runtime, null);

    /// <summary>
    /// 没有获取到
    /// </summary>
    /// <param name="reason">原因</param>
    public static GameRuntimeAcquisition Failure(string reason) => new(null, reason);
}
