using System;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 运行开始时无法确定运行账户（读不到游戏里的 UID、账户正在其他实例运行等）：
/// 没有执行任何任务，整次运行进入待处理，消息原样展示给用户。
/// </summary>
/// <param name="message">面向用户的原因与处理提示。</param>
internal sealed class PuloniaRunAccountException(string message) : Exception(message);
