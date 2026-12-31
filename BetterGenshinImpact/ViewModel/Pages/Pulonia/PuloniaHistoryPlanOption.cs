namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// 执行记录窗口中“按计划筛选”的一个选项。
/// </summary>
/// <param name="PlanId">计划 ID；为空表示全部计划。</param>
/// <param name="Name">显示的计划名。</param>
public sealed record PuloniaHistoryPlanOption(string? PlanId, string Name);
