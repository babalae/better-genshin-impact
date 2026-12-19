namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 任务识别到的一种获得物：领奖识别的奖励，或地图追踪统计的拾取。
/// </summary>
/// <param name="Name">物品名称。</param>
/// <param name="Count">数量；没有识别出数量时为 null。</param>
public sealed record PuloniaTaskGain(string Name, int? Count);
