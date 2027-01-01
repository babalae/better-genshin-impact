namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 一次运行的结束状态。
/// </summary>
/// <param name="Status">最终状态</param>
/// <param name="Message">可以直接展示的原因</param>
public sealed record PuloniaRunResult(PuloniaTaskRunStatus Status, string Message);
