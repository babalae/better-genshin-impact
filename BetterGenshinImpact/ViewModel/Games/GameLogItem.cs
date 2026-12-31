using Serilog.Events;

namespace BetterGenshinImpact.ViewModel.Games;

/// <summary>
/// 界面上的一条日志。
/// </summary>
/// <param name="Time">本地时间，例如“12:03:11”</param>
/// <param name="Text">正文；有异常时另起一行写异常的第一行，完整内容在日志文件中</param>
/// <param name="Level">级别，决定颜色</param>
public sealed record GameLogItem(string Time, string Text, LogEventLevel Level);
